using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OrderService;
using Xunit;

namespace OrderService.Tests;

public sealed class OrderAuditTests
{
    [Fact]
    public void RecordsCreationAndOnlySuccessfulTransitionsInSequence()
    {
        var repository = new OrderRepository();
        repository.AddOrder(new Order(" ORD-1 ", "Cliente", 120m, " pending "));
        var created = repository.GetOrderHistory("ORD-1");
        Assert.Single(created);
        Assert.Equal(1, created[0].Sequence);
        Assert.Null(created[0].PreviousStatus);
        Assert.Equal("PENDING", created[0].Status);
        Assert.Equal("ORD-1", created[0].OrderId);

        repository.UpdateOrderStatus("ORD-1", "confirmed");
        repository.UpdateOrderStatus("ORD-1", "CONFIRMED"); // idempotent
        repository.UpdateOrderStatus("ORD-1", "SHIPPED");
        Assert.Throws<InvalidOperationException>(() => repository.UpdateOrderStatus("ORD-1", "PENDING"));
        Assert.Throws<ArgumentException>(() => repository.UpdateOrderStatus("ORD-1", "UNKNOWN"));

        var events = repository.GetOrderHistory(" ORD-1 ");
        Assert.Equal(new[] { 1, 2, 3 }, events.Select(e => e.Sequence));
        Assert.Equal(new string?[] { null, "PENDING", "CONFIRMED" },
                     events.Select(e => e.PreviousStatus));
        Assert.Equal(new[] { "PENDING", "CONFIRMED", "SHIPPED" },
                     events.Select(e => e.Status));
        Assert.Equal("SHIPPED", repository.GetOrderById("ORD-1")?.Status);
        Assert.All(events, e => Assert.Equal(TimeSpan.Zero, e.OccurredAtUtc.Offset));

        // An earlier snapshot cannot observe later append operations.
        Assert.Single(created);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<OrderStatusEvent>)events).Clear());
    }

    [Fact]
    public void RejectsUnknownOrdersAndLeavesHistoryUnchanged()
    {
        var repository = new OrderRepository();
        repository.AddOrder(new Order("ORD-2", "Cliente", 20m, "PENDING"));
        Assert.Throws<ArgumentException>(() => repository.GetOrderHistory(" "));
        Assert.Throws<KeyNotFoundException>(() => repository.GetOrderHistory("missing"));
        Assert.Throws<InvalidOperationException>(() =>
            repository.UpdateOrderStatus("ORD-2", "DELIVERED"));
        Assert.Single(repository.GetOrderHistory("ORD-2"));
    }

    [Fact]
    public void StaleExpectedStatusAndDuplicateRegistrationNeverAppend()
    {
        var repository = new OrderRepository();
        repository.AddOrder(new Order("ORD-4", "Cliente", 20m, "PENDING"));
        repository.AddOrder(new Order("ORD-5", "Cliente", 20m, "PENDING"));
        repository.UpdateOrderStatus("ORD-4", "confirmed", "pending");

        Assert.Throws<InvalidOperationException>(() =>
            repository.UpdateOrderStatus("ORD-4", "SHIPPED", "PENDING"));
        Assert.Throws<InvalidOperationException>(() =>
            repository.UpdateOrderStatus("ORD-4", "CONFIRMED", "PENDING"));
        Assert.Throws<InvalidOperationException>(() =>
            repository.AddOrder(new Order(" ORD-4 ", "Cliente", 20m, "PENDING")));
        repository.UpdateOrderStatus("ORD-4", "CONFIRMED", "CONFIRMED");

        Assert.Equal(new[] { "PENDING", "CONFIRMED" },
                     repository.GetOrderHistory("ORD-4").Select(e => e.Status));
        Assert.Equal("CONFIRMED", repository.GetOrderById("ORD-4")?.Status);
        Assert.Single(repository.GetOrderHistory("ORD-5"));
    }

    [Fact]
    public void KeepsHistoryInChronologicalOrderWhenClockMovesBackwards()
    {
        var start = new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
        var clock = new AdjustableClock { Current = start };
        var repository = new OrderRepository(clock);
        repository.AddOrder(new Order("FICTICIO-1", "Cliente de teste", 20m, "PENDING"));

        clock.Current = start.AddMinutes(4);
        repository.UpdateOrderStatus("FICTICIO-1", "CONFIRMED");
        clock.Current = start.AddMinutes(1);
        var receipt = repository.UpdateOrderStatusWithHistory("FICTICIO-1", "SHIPPED", "CONFIRMED");
        Assert.Equal(new[] { start, start.AddMinutes(4), start.AddMinutes(4) },
            receipt.History.Select(entry => entry.OccurredAtUtc));

        repository.AddOrder(new Order("FICTICIO-2", "Cliente de teste", 30m, "PENDING"));
        Assert.Equal(start.AddMinutes(1), Assert.Single(repository.GetOrderHistory("FICTICIO-2")).OccurredAtUtc);

        clock.Current = start.AddMinutes(8);
        repository.UpdateOrderStatus("FICTICIO-1", "DELIVERED");
        Assert.Equal(start.AddMinutes(8), repository.GetOrderHistory("FICTICIO-1")[3].OccurredAtUtc);
        Assert.Equal(3, receipt.History.Count);
    }

    [Fact]
    public void FailedTimeReadLeavesRegistrationAndTransitionUntouched()
    {
        var clock = new AdjustableClock { Fail = true };
        var repository = new OrderRepository(clock);
        var order = new Order("FICTICIO-1", "Cliente de teste", 20m, "PENDING");

        Assert.Throws<InvalidOperationException>(() => repository.AddOrder(order));
        Assert.Null(repository.GetOrderById(order.OrderId));
        Assert.Empty(repository.GetAllOrders());

        clock.Fail = false;
        repository.AddOrder(order);
        clock.Fail = true;
        Assert.Throws<InvalidOperationException>(() =>
            repository.UpdateOrderStatus(order.OrderId, "CONFIRMED", "PENDING"));
        Assert.Equal("PENDING", repository.GetOrderById(order.OrderId)?.Status);
        Assert.Single(repository.GetOrderHistory(order.OrderId));
    }

    private sealed class AdjustableClock : TimeProvider
    {
        public DateTimeOffset Current { get; set; }
        public bool Fail { get; set; }
        public override DateTimeOffset GetUtcNow() =>
            Fail ? throw new InvalidOperationException("Relógio de teste indisponível") : Current;
    }

    [Fact]
    public void ConcurrentTransitionsProduceOneEventPerCommittedChange()
    {
        var repository = new OrderRepository();
        repository.AddOrder(new Order("ORD-3", "Cliente", 20m, "CONFIRMED"));

        Parallel.For(0, 100, index =>
        {
            try
            {
                repository.UpdateOrderStatus("ORD-3", index % 2 == 0 ? "SHIPPED" : "CANCELLED");
            }
            catch (InvalidOperationException)
            {
                // Another thread selected the only allowed next status first.
            }
        });

        var events = repository.GetOrderHistory("ORD-3");
        Assert.Equal(2, events.Count);
        Assert.Equal(1, events[0].Sequence);
        Assert.Equal(2, events[1].Sequence);
        Assert.Equal("CONFIRMED", events[1].PreviousStatus);
        Assert.Equal(repository.GetOrderById("ORD-3")?.Status, events[1].Status);
    }
}
