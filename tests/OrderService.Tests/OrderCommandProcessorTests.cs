using Xunit;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace OrderService.Tests;

public sealed class OrderCommandProcessorTests
{
    private sealed class BlockingClock : TimeProvider, IDisposable
    {
        public ManualResetEventSlim Entered { get; } = new();
        public ManualResetEventSlim Release { get; } = new();
        public override DateTimeOffset GetUtcNow()
        {
            Entered.Set();
            if (!Release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return DateTimeOffset.UnixEpoch;
        }
        public void Dispose() { Release.Set(); Entered.Dispose(); Release.Dispose(); }
    }

    [Fact]
    public async Task BoundedQueueRejectsOverloadAndPreAdmissionCancellationAndDrainsOnStop()
    {
        using var clock = new BlockingClock();
        var repository = new OrderRepository(clock);
        var processor = new OrderCommandProcessor(repository, 1);
        await processor.StartAsync(default);
        try
        {
            using var canceled = new CancellationTokenSource();
            var first = processor.CreateAsync(new Order("A", "Demo", 10m, "PENDING"), canceled.Token);
            Assert.True(clock.Entered.Wait(TimeSpan.FromSeconds(5)));
            var second = processor.CreateAsync(new Order("B", "Demo", 20m, "PENDING"));
            canceled.Cancel(); // admitted commands are not silently discarded
            await Assert.ThrowsAsync<OrderQueueUnavailableException>(() =>
                processor.CreateAsync(new Order("C", "Demo", 30m, "PENDING")));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                processor.CreateAsync(new Order("D", "Demo", 40m, "PENDING"), canceled.Token));
            var stopping = processor.StopAsync(default);
            Assert.False(stopping.IsCompleted);
            await Assert.ThrowsAsync<OrderQueueUnavailableException>(() =>
                processor.CreateAsync(new Order("E", "Demo", 50m, "PENDING")));
            clock.Release.Set();
            Assert.Equal("A", (await first).Order.OrderId);
            Assert.Equal("B", (await second).Order.OrderId);
            await stopping.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(new[] { "A", "B" }, repository.GetAllOrders().Select(o => o.OrderId));
        }
        finally { clock.Release.Set(); await processor.StopAsync(default); }
    }

    [Fact]
    public async Task HttpOverloadReturns503WithoutMutation()
    {
        using var clock = new BlockingClock();
        var repository = new OrderRepository(clock);
        const string token = "synthetic-local-queue-token-123456789";
        await using var app = OrderHttpApi.Create(repository, token, 0);
        await app.StartAsync();
        var commands = app.Services.GetRequiredService<OrderCommandProcessor>();
        try
        {
            var first = commands.CreateAsync(new Order("ACTIVE", "Demo", 1m, "PENDING"));
            Assert.True(clock.Entered.Wait(TimeSpan.FromSeconds(5)));
            var waiting = Enumerable.Range(0, 64).Select(i =>
                commands.CreateAsync(new Order($"QUEUED-{i}", "Demo", 1m, "PENDING"))).ToArray();
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
            using var client = new HttpClient { BaseAddress = new Uri(Assert.Single(addresses.Addresses)) };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await client.PostAsJsonAsync("/orders",
                new { orderId = "REJECTED", customerName = "Demo", totalAmount = 1m });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Contains("command_queue_unavailable", await response.Content.ReadAsStringAsync());
            clock.Release.Set();
            await first;
            await Task.WhenAll(waiting);
            Assert.Equal(65, repository.GetAllOrders().Count);
            Assert.Null(repository.GetOrderById("REJECTED"));
        }
        finally { clock.Release.Set(); await app.StopAsync(); }
    }

    [Fact]
    public async Task FailedCommandsDoNotPoisonWorkerAndExpectedStatusStillArbitrates()
    {
        var repository = new OrderRepository();
        var processor = new OrderCommandProcessor(repository);
        await processor.StartAsync(default);
        try
        {
            var receipt = await processor.CreateAsync(new Order("A", "Demo", 49.90m, "PENDING"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                processor.CreateAsync(new Order("A", "Demo", 60m, "PENDING")));
            var confirmed = processor.TransitionAsync("A", "CONFIRMED", "PENDING");
            var cancelled = processor.TransitionAsync("A", "CANCELLED", "PENDING");
            Assert.Equal("CONFIRMED", (await confirmed).Order.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() => cancelled);
            Assert.Equal("PENDING", receipt.Order.Status);
            Assert.Equal(49.90m, (await processor.TransitionAsync("A", "SHIPPED", "CONFIRMED")).Order.TotalAmount);
            Assert.Equal(3, repository.GetOrderHistory("A").Count);
        }
        finally { await processor.StopAsync(default); }
        await Assert.ThrowsAsync<OrderQueueUnavailableException>(() =>
            processor.CreateAsync(new Order("NEW", "Demo", 1m, "PENDING")));
        var restartedRepository = new OrderRepository();
        var restarted = new OrderCommandProcessor(restartedRepository);
        await restarted.StartAsync(default);
        try { Assert.Empty(restartedRepository.GetAllOrders()); }
        finally { await restarted.StopAsync(default); }
    }
}
