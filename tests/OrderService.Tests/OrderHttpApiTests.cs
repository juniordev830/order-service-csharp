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
            repository.AddOrder(new Order("OVERFLOW", "Synthetic", decimal.MaxValue, "PENDING"));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync("/summary/orders")).StatusCode);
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
}
