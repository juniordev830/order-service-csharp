using OrderService;
using Xunit;

namespace OrderService.Tests;

public sealed class OrderSnapshotTests
{
    [Fact]
    public void ReadsOrderAndHistoryTogetherWithoutLeakingMutability()
    {
        var repository = NewRepository();
        var original = Assert.IsType<OrderWithHistory>(repository.GetOrderWithHistory("  FICTICIO-1  "));
        Assert.Equal("PENDING", original.Order.Status);
        Assert.Equal("PENDING", Assert.Single(original.History).Status);
        Assert.Throws<NotSupportedException>(() => ((IList<OrderStatusEvent>)original.History).Clear());

        repository.UpdateOrderStatus("FICTICIO-1", "CONFIRMED", "PENDING");
        var updated = Assert.IsType<OrderWithHistory>(repository.GetOrderWithHistory("FICTICIO-1"));
        Assert.Equal("CONFIRMED", updated.Order.Status);
        Assert.Equal(new[] { "PENDING", "CONFIRMED" }, updated.History.Select(item => item.Status));
        Assert.Equal(original.Order.Status, Assert.Single(original.History).Status);
        Assert.Equal(repository.GetOrderById("FICTICIO-1"), updated.Order);
        Assert.Equal(repository.GetOrderHistory("FICTICIO-1"), updated.History);
    }

    [Fact]
    public void MissingOrderAndBlankIdDoNotInventHistory()
    {
        var repository = NewRepository();
        Assert.Null(repository.GetOrderWithHistory(null));
        Assert.Null(repository.GetOrderWithHistory(" "));
        Assert.Null(repository.GetOrderWithHistory("FICTICIO-AUSENTE"));
        Assert.Null(repository.GetOrderWithHistory("ficticio-1"));
        Assert.Throws<KeyNotFoundException>(() => repository.GetOrderHistory("FICTICIO-AUSENTE"));
    }

    [Fact]
    public async Task ConcurrentReadsSeeOnlyCoherentSnapshots()
    {
        var repository = NewRepository();
        foreach (var next in new[] { "CONFIRMED", "SHIPPED", "DELIVERED" })
        {
            await Task.WhenAll(
                Task.Run(() => repository.UpdateOrderStatus("FICTICIO-1", next)),
                Task.Run(() =>
                {
                    for (int index = 0; index < 150; index++)
                    {
                        var snapshot = Assert.IsType<OrderWithHistory>(repository.GetOrderWithHistory("FICTICIO-1"));
                        Assert.Equal(snapshot.Order.Status, snapshot.History[^1].Status);
                        Assert.Equal(snapshot.History.Count, snapshot.History[^1].Sequence);
                    }
                }));
        }

        var final = Assert.IsType<OrderWithHistory>(repository.GetOrderWithHistory("FICTICIO-1"));
        Assert.Equal("DELIVERED", final.Order.Status);
        Assert.Equal(new[] { "PENDING", "CONFIRMED", "SHIPPED", "DELIVERED" },
            final.History.Select(item => item.Status));
    }

    private static OrderRepository NewRepository()
    {
        var repository = new OrderRepository();
        repository.AddOrder(new Order("FICTICIO-1", "Cliente inventado", 25m, "PENDING"));
        return repository;
    }
}
