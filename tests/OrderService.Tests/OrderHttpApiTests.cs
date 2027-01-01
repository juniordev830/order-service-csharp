using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace OrderService.Tests;

public sealed class OrderHttpApiTests
{
    private const string Token = "synthetic-test-token-0123456789-abcd";

    private sealed class ReportClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task HistoricalCountsUseInclusiveRecordedEventsWithoutExposingDetails()
    {
        var clock = new ReportClock { Now = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero) };
        var repository = new OrderRepository(clock);
        repository.AddOrder(new Order("A", "Synthetic private fixture", decimal.MaxValue, "PENDING"));
        clock.Now = clock.Now.AddSeconds(1);
        repository.UpdateOrderStatus("A", "CONFIRMED");
        repository.UpdateOrderStatus("A", "SHIPPED");
        clock.Now = clock.Now.AddSeconds(1);
        repository.AddOrder(new Order("B", "Synthetic private fixture", 1m, "CANCELLED"));
        await using var app = OrderHttpApi.Create(repository, Token, 0);
        await app.StartAsync();
        try
        {
            var address = Assert.Single(app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses);
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            const string path = "/summary/orders/counts/as-of";
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path + "?at=2027-01-01T00:00:01Z")).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            foreach (var (at, total, pending, shipped, cancelled) in new[]
            {
                ("2026-12-31T23:59:59.9999999Z", 0, 0, 0, 0),
                ("2027-01-01T00:00:00Z", 1, 1, 0, 0),
                ("2027-01-01T00:00:00.9999999Z", 1, 1, 0, 0),
                ("2027-01-01T00:00:01Z", 1, 0, 1, 0),
                ("2027-01-01T00:00:02Z", 2, 0, 1, 1)
            })
            {
                using var response = await client.GetAsync(path + "?at=" + at);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Assert.Equal(2, json.RootElement.EnumerateObject().Count());
                Assert.Equal(total, json.RootElement.GetProperty("orderCount").GetInt32());
                var counts = json.RootElement.GetProperty("countsByStatus");
                Assert.Equal(5, counts.EnumerateObject().Count());
                Assert.Equal(total, counts.EnumerateObject().Sum(x => x.Value.GetInt32()));
                Assert.Equal(pending, counts.GetProperty("PENDING").GetInt32());
                Assert.Equal(shipped, counts.GetProperty("SHIPPED").GetInt32());
                Assert.Equal(cancelled, counts.GetProperty("CANCELLED").GetInt32());
                Assert.DoesNotContain("Synthetic private fixture", json.RootElement.GetRawText());
            }
            foreach (var query in new[] { "", "?at=", "?at=2027-02-30T00:00:00Z",
                "?at=2027-01-01", "?at=2027-01-01T00:00:00", "?at=2027-01-01T00:00:00Z&AT=2027-01-01T00:00:02Z",
                "?at=2027-01-01T00:00:00Z&other=1", "?at=2027-01-01T00:00:00.12345678Z", "?at=2027-01-01T00:00:00.Z" })
            {
                using var invalid = await client.GetAsync(path + query);
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            }
            Assert.Equal(2, repository.GetAllOrders().Count);
            Assert.Equal(3, repository.GetOrderHistory("A").Count);
        }
        finally { await app.StopAsync(); }
    }

    [Fact]
    public async Task MalformedUnicodeJsonIsRejectedBeforeAnyCommand()
    {
        var repository = new OrderRepository();
        await using var app = OrderHttpApi.Create(repository, Token, 0);
        await app.StartAsync();
        try
        {
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
            using var client = new HttpClient { BaseAddress = new Uri(Assert.Single(addresses.Addresses)) };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            var fixtures = new[]
            {
                System.Text.Encoding.UTF8.GetBytes("{\"orderId\":\"BAD\",\"customerName\":\"Demo\",\"totalAmount\":1,\"\\uD800\":0}"),
                System.Text.Encoding.UTF8.GetBytes("{\"orderId\":\"BAD\",\"customerName\":\"\\uD800\",\"totalAmount\":1}"),
                "{\"orderId\":\"BAD\",\"customerName\":\""u8.ToArray().Concat(new byte[] { 0xff })
                    .Concat("\",\"totalAmount\":1}"u8.ToArray()).ToArray(),
                "{\"orderId\":\"BAD\",\"customerName\":\"Demo\",\"totalAmount\":1,\""u8.ToArray()
                    .Concat(new byte[] { 0xff }).Concat("\":0}"u8.ToArray()).ToArray()
            };
            foreach (var bytes in fixtures)
            {
                using var body = new ByteArrayContent(bytes);
                body.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                using var response = await client.PostAsync("/orders", body);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                Assert.Contains("invalid_request", await response.Content.ReadAsStringAsync());
                Assert.Empty(repository.GetAllOrders());
            }
            using var valid = await client.PostAsJsonAsync("/orders", new
                { orderId = "OK", customerName = "Demo 🚲", totalAmount = 1m });
            Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
            Assert.Equal("Demo 🚲", repository.GetOrderById("OK")!.CustomerName);
            using var malformedStatus = new StringContent(
                "{\"nextStatus\":\"CONFIRMED\",\"expectedStatus\":\"\\uDC00\"}",
                System.Text.Encoding.UTF8, "application/json");
            using var invalidPatch = await client.PatchAsync("/orders/OK/status", malformedStatus);
            Assert.Equal(HttpStatusCode.BadRequest, invalidPatch.StatusCode);
            Assert.Contains("invalid_request", await invalidPatch.Content.ReadAsStringAsync());
            Assert.Equal("PENDING", repository.GetOrderById("OK")!.Status);
            Assert.Single(repository.GetOrderHistory("OK"));
        }
        finally { await app.StopAsync(); }
    }

    [Fact]
    public async Task OrderListRejectsUnknownOrRepeatedFiltersWithoutReturningUnfilteredData()
    {
        var repository = new OrderRepository();
        repository.AddOrder(new Order("DEMO-A", "Synthetic private fixture", 1m, "PENDING"));
        repository.AddOrder(new Order("DEMO-B", "Synthetic private fixture", 2m, "CONFIRMED"));
        await using var app = OrderHttpApi.Create(repository, Token, 0);
        await app.StartAsync();
        try
        {
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
            using var client = new HttpClient { BaseAddress = new Uri(Assert.Single(addresses.Addresses)) };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            foreach (var query in new[] {
                "state=PENDING", "status=PENDING&privateFixture=1",
                "page=0&page=1", "pageSize=1&PAGESIZE=2",
                "status=PENDING&STATUS=CONFIRMED", "status=PENDING&status=PENDING",
                "status=", "page=", "pageSize=", "page=abc", "pageSize=2147483648"
            })
            {
                using var result = await client.GetAsync("/orders?" + query);
                Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
                Assert.True(result.Headers.CacheControl?.NoStore);
                using var error = JsonDocument.Parse(await result.Content.ReadAsStringAsync());
                Assert.Equal("invalid_filter", error.RootElement.GetProperty("error").GetString());
                Assert.DoesNotContain("Synthetic private fixture", error.RootElement.GetRawText());
            }
            using var valid = await client.GetAsync("/orders?STATUS=pending&PAGE=0&pageSize=1");
            Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
            using var page = JsonDocument.Parse(await valid.Content.ReadAsStringAsync());
            Assert.Equal(1, page.RootElement.GetProperty("totalMatching").GetInt32());
            Assert.Equal("DEMO-A", Assert.Single(page.RootElement.GetProperty("items").EnumerateArray()).GetProperty("orderId").GetString());
            Assert.Equal(2, repository.GetAllOrders().Count);
        }
        finally { await app.StopAsync(); }
    }

    [Fact]
    public async Task OrderListSupportsInclusiveAmountRangeAndRejectsMalformedRanges()
    {
        var repository = new OrderRepository();
        repository.AddOrder(new Order("A", "Synthetic", 1.25m, "PENDING"));
        repository.AddOrder(new Order("B", "Synthetic", 2m, "PENDING"));
        repository.AddOrder(new Order("C", "Synthetic", 2m, "CONFIRMED"));
        repository.AddOrder(new Order("D", "Synthetic", 3m, "PENDING"));
        await using var app = OrderHttpApi.Create(repository, Token, 0);
        await app.StartAsync();
        try
        {
            var address = Assert.Single(app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses);
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/orders?minAmount=1.25&maxAmount=2")).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            using var valid = await client.GetAsync("/orders?MINAMOUNT=1.25&maxAmount=2&status=pending&pageSize=1&page=1");
            Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
            using var json = JsonDocument.Parse(await valid.Content.ReadAsStringAsync());
            Assert.Equal(2, json.RootElement.GetProperty("totalMatching").GetInt32());
            Assert.Equal(4, json.RootElement.GetProperty("totalOrders").GetInt32());
            Assert.Equal(3.25m, json.RootElement.GetProperty("matchingAmount").GetDecimal());
            Assert.Equal("B", Assert.Single(json.RootElement.GetProperty("items").EnumerateArray()).GetProperty("orderId").GetString());
            foreach (var query in new[] { "minAmount=1", "maxAmount=2", "minAmount=&maxAmount=2",
                "minAmount=2&maxAmount=1", "minAmount=-1&maxAmount=2", "minAmount=1,25&maxAmount=2",
                "minAmount=1e0&maxAmount=2", "minAmount=1&MINAMOUNT=1&maxAmount=2",
                "minAmount=0.00000000000000000000000000001&maxAmount=2" })
            {
                using var invalid = await client.GetAsync("/orders?" + query);
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
                Assert.True(invalid.Headers.CacheControl?.NoStore);
                using var error = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync());
                Assert.Equal("invalid_filter", error.RootElement.GetProperty("error").GetString());
                Assert.Single(error.RootElement.EnumerateObject());
            }
            Assert.Equal(4, repository.GetAllOrders().Count);
        }
        finally { await app.StopAsync(); }
    }

    [Fact]
    public async Task LocalApiRequiresAuthenticationAndEnforcesAtomicLifecycle()
    {
        var repository = new OrderRepository();
        await using var app = OrderHttpApi.Create(repository, Token, 0);
        await app.StartAsync();
        try
        {
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
            var address = Assert.Single(addresses.Addresses);
            Assert.StartsWith("http://127.0.0.1:", address);
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/orders")).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token + "x");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/orders")).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            using (var wrongHost = new HttpRequestMessage(HttpMethod.Get, "/orders"))
            {
                wrongHost.Headers.Host = "attacker.example";
                Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(wrongHost)).StatusCode);
            }
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/orders", new
            { orderId = "BAD", customerName = "Demo", totalAmount = 1, status = "DELIVERED" })).StatusCode);
            using var oversized = new StringContent(new string(' ', 20 * 1024), System.Text.Encoding.UTF8, "application/json");
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await client.PostAsync("/orders", oversized)).StatusCode);
            using (var chunked = new HttpRequestMessage(HttpMethod.Post, "/orders"))
            {
                chunked.Content = new StringContent(new string(' ', 20 * 1024),
                    System.Text.Encoding.UTF8, "application/json");
                chunked.Headers.TransferEncodingChunked = true;
                Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await client.SendAsync(chunked)).StatusCode);
            }
            foreach (string badJson in new[] {
                "{\"orderId\":\"DUP\",\"customerName\":\"Demo\",\"totalAmount\":1,\"totalAmount\":2}",
                "{\"orderId\":\"DUP\",\"customerName\":\"Demo\",\"totalAmount\":1,\"TOTALAMOUNT\":2}" })
            {
                using var body = new StringContent(badJson, System.Text.Encoding.UTF8, "application/json");
                Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/orders", body)).StatusCode);
            }
            Assert.Equal(HttpStatusCode.BadRequest,
                (await client.PostAsJsonAsync("/orders", new { orderId = "BAD-TEXT", customerName = "Demo\n", totalAmount = 1 })).StatusCode);
            Assert.Empty(repository.GetAllOrders());
            using (var textBody = new StringContent("{}", System.Text.Encoding.UTF8, "text/plain"))
                Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await client.PostAsync("/orders", textBody)).StatusCode);
            using (var malformed = new StringContent("{", System.Text.Encoding.UTF8, "application/json"))
                Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/orders", malformed)).StatusCode);
            var sample = new { orderId = "TEST-1", customerName = "Demo", totalAmount = 49.90m };
            var created = await client.PostAsJsonAsync("/orders", sample);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var receipt = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            Assert.Equal("PENDING", receipt.RootElement.GetProperty("order").GetProperty("status").GetString());
            Assert.Single(receipt.RootElement.GetProperty("history").EnumerateArray());
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/orders", sample)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/orders", new { orderId = "BAD", customerName = "Demo", totalAmount = -1 })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PatchAsJsonAsync("/orders/TEST-1/status", new { nextStatus = "DELIVERED", expectedStatus = "PENDING" })).StatusCode);
            using (var duplicateStatus = new StringContent(
                "{\"nextStatus\":\"CONFIRMED\",\"expectedStatus\":\"PENDING\",\"EXPECTEDSTATUS\":\"CONFIRMED\"}",
                System.Text.Encoding.UTF8, "application/json"))
            {
                Assert.Equal(HttpStatusCode.BadRequest,
                    (await client.PatchAsync("/orders/TEST-1/status", duplicateStatus)).StatusCode);
            }
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PatchAsJsonAsync("/orders/TEST-1/status",
                new { nextStatus = "CONFIRMED\n", expectedStatus = "PENDING" })).StatusCode);
            Assert.Single(repository.GetOrderHistory("TEST-1"));
            var attempts = await Task.WhenAll(
                client.PatchAsJsonAsync("/orders/TEST-1/status", new { nextStatus = "CONFIRMED", expectedStatus = "PENDING" }),
                client.PatchAsJsonAsync("/orders/TEST-1/status", new { nextStatus = "CANCELLED", expectedStatus = "PENDING" }));
            Assert.Single(attempts, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(attempts, response => response.StatusCode == HttpStatusCode.Conflict);
            var response = await client.GetAsync("/orders/TEST-1");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(49.90m, json.RootElement.GetProperty("order").GetProperty("totalAmount").GetDecimal());
            Assert.Equal(2, json.RootElement.GetProperty("history").GetArrayLength());
            Assert.Equal("PENDING", receipt.RootElement.GetProperty("order").GetProperty("status").GetString());
            Assert.Single(receipt.RootElement.GetProperty("history").EnumerateArray());
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/orders/NOT-FOUND")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/orders?pageSize=101")).StatusCode);
            Assert.Single(repository.GetAllOrders());
        }
        finally { await app.StopAsync(); }
    }

    [Fact]
    public async Task FinancialSummaryRequiresTokenAndOmitsPrivateFields()
    {
        var repository = new OrderRepository();
        repository.AddOrder(new Order("PRIVATE-ID", "PRIVATE-CUSTOMER", 49.90m, "PENDING"));
        repository.AddOrder(new Order("OTHER-ID", "Other Customer", 10.10m, "CANCELLED"));
        await using var app = OrderHttpApi.Create(repository, Token, 0);
        await app.StartAsync();
        try
        {
            var address = Assert.Single(app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses);
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/summary/orders")).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            using var response = await client.GetAsync("/summary/orders");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("PRIVATE", body);
            Assert.DoesNotContain("OTHER-ID", body);
            Assert.DoesNotContain("Other Customer", body);
            using var json = JsonDocument.Parse(body);
            Assert.Equal(2, json.RootElement.GetProperty("orderCount").GetInt32());
            Assert.Equal(60m, json.RootElement.GetProperty("recordedTotal").GetDecimal());
            Assert.Equal(49.90m, json.RootElement.GetProperty("inProgressAmount").GetDecimal());
            Assert.Equal(10.10m, json.RootElement.GetProperty("cancelledAmount").GetDecimal());
            Assert.Equal(0m, json.RootElement.GetProperty("deliveredAmount").GetDecimal());
            Assert.Equal(30m, json.RootElement.GetProperty("averageOrderAmount").GetDecimal());
            Assert.Equal(7, json.RootElement.EnumerateObject().Count());
            Assert.Equal(2, repository.GetAllOrders().Count);
            using var mistyped = await client.GetAsync("/summary/orders?status=PENDING");
            Assert.Equal(HttpStatusCode.BadRequest, mistyped.StatusCode);
            Assert.True(mistyped.Headers.CacheControl?.NoStore);
            using var mistake = JsonDocument.Parse(await mistyped.Content.ReadAsStringAsync());
            Assert.Equal("invalid_filter", mistake.RootElement.GetProperty("error").GetString());
            Assert.Single(mistake.RootElement.EnumerateObject());
            repository.AddOrder(new Order("OVERFLOW", "Synthetic", decimal.MaxValue, "PENDING"));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync("/summary/orders")).StatusCode);
            using var counts = await client.GetAsync("/summary/orders/counts");
            Assert.Equal(HttpStatusCode.OK, counts.StatusCode);
            Assert.True(counts.Headers.CacheControl?.NoStore);
            using var countsJson = JsonDocument.Parse(await counts.Content.ReadAsStringAsync());
            Assert.Equal(3, countsJson.RootElement.GetProperty("orderCount").GetInt32());
            Assert.Equal(2, countsJson.RootElement.GetProperty("countsByStatus").GetProperty("PENDING").GetInt32());
            Assert.Equal(1, countsJson.RootElement.GetProperty("countsByStatus").GetProperty("CANCELLED").GetInt32());
            Assert.Equal(2, countsJson.RootElement.EnumerateObject().Count());
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/summary/orders/counts?status=PENDING")).StatusCode);

        }
        finally { await app.StopAsync(); }
    }

    [Fact]
    public async Task LocalApiTextBoundariesMatchRepositoryMutationLimits()
    {
        var repository = new OrderRepository(capacity: 1);
        await using var app = OrderHttpApi.Create(repository, Token, 0);
        await app.StartAsync();
        try
        {
            var address = Assert.Single(app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses);
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            var id = new string('x', 80);
            var customer = new string('é', 198) + "🚲";
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/orders", new
                { orderId = id + "x", customerName = customer, totalAmount = 2m })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/orders", new
                { orderId = id, customerName = customer + "x", totalAmount = 2m })).StatusCode);
            Assert.Empty(repository.GetAllOrders());
            var created = await client.PostAsJsonAsync("/orders", new
                { orderId = id, customerName = customer, totalAmount = 2m });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            Assert.Equal(customer, repository.GetOrderById(id)!.CustomerName);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PatchAsJsonAsync($"/orders/{id}/status", new
                { expectedStatus = "PENDING", nextStatus = new string(' ', 24) + "CONFIRMED" })).StatusCode);
            Assert.Single(repository.GetOrderHistory(id));
            Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync($"/orders/{id}/status", new
                { expectedStatus = new string(' ', 25) + "PENDING", nextStatus = new string(' ', 23) + "CONFIRMED" })).StatusCode);
            Assert.Equal(2, repository.GetOrderHistory(id).Count);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/orders/{id}")).StatusCode);
        }
        finally { await app.StopAsync(); }
    }

    [Fact]
    public void CreationReceiptRemainsAtCreationEvenWhenTheOrderTransitions()
    {
        var repository = new OrderRepository();
        var receipt = repository.AddOrderWithHistory(new Order("  TEST-2  ", "Demo", 10m, " pending "));
        Assert.Equal("TEST-2", receipt.Order.OrderId);
        Assert.Equal("PENDING", receipt.Order.Status);
        Assert.Single(receipt.History);
        repository.UpdateOrderStatus("TEST-2", "CONFIRMED", "PENDING");
        Assert.Equal("PENDING", receipt.Order.Status);
        Assert.Single(receipt.History);
        Assert.Equal(2, repository.GetOrderHistory("TEST-2").Count);
        Assert.Throws<InvalidOperationException>(() =>
            repository.AddOrderWithHistory(new Order("TEST-2", "Demo", 10m, "PENDING")));
        Assert.Equal(2, repository.GetOrderHistory("TEST-2").Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("                                  ")]
    [InlineData("short")]
    public void ConfigurationRejectsInvalidTokens(string token) =>
        Assert.Throws<ArgumentException>(() => OrderHttpApi.Create(new OrderRepository(), token, 0));

    [Fact]
    public async Task FullCatalogReturnsDistinctErrorAndPreservesAcceptedOrders()
    {
        var repository = new OrderRepository(capacity: 4);
        await using var app = OrderHttpApi.Create(repository, Token, 0);
        await app.StartAsync();
        try
        {
            var address = Assert.Single(app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses);
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(i =>
                client.PostAsJsonAsync("/orders", new { orderId = $"FIXTURE-{i}", customerName = "Synthetic", totalAmount = 2m })));
            try
            {
                Assert.Equal(4, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
                var rejected = responses.Where(response => response.StatusCode == HttpStatusCode.InsufficientStorage).ToArray();
                Assert.Equal(8, rejected.Length);
                foreach (var response in rejected)
                {
                    Assert.True(response.Headers.CacheControl?.NoStore);
                    using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                    Assert.Equal("order_catalog_full", body.RootElement.GetProperty("error").GetString());
                }
                var snapshot = repository.GetAllOrders();
                Assert.Equal(4, snapshot.Count);
                Assert.All(snapshot, order => Assert.Single(repository.GetOrderHistory(order.OrderId)));
                for (var i = 0; i < responses.Length; i++)
                    if (responses[i].StatusCode == HttpStatusCode.InsufficientStorage)
                        Assert.Null(repository.GetOrderById($"FIXTURE-{i}"));

                var existing = snapshot[0].OrderId;
                using var duplicate = await client.PostAsJsonAsync("/orders", new
                { orderId = existing, customerName = "Synthetic", totalAmount = 2m });
                Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
                using var transition = await client.PatchAsJsonAsync($"/orders/{existing}/status",
                    new { expectedStatus = "PENDING", nextStatus = "CONFIRMED" });
                Assert.Equal(HttpStatusCode.OK, transition.StatusCode);
                using var read = await client.GetAsync($"/orders/{existing}");
                Assert.Equal(HttpStatusCode.OK, read.StatusCode);
                using var summary = await client.GetAsync("/summary/orders");
                using var summaryBody = JsonDocument.Parse(await summary.Content.ReadAsStringAsync());
                Assert.Equal(4, summaryBody.RootElement.GetProperty("orderCount").GetInt32());
                Assert.Equal(8m, summaryBody.RootElement.GetProperty("recordedTotal").GetDecimal());
            }
            finally { foreach (var response in responses) response.Dispose(); }
        }
        finally { await app.StopAsync(); }
    }

}
