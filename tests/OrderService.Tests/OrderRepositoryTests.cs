using OrderService;
using Xunit;

namespace OrderService.Tests;

public sealed class OrderRepositoryTests
{
    [Fact]
    public void AddOrderAndGetOrderByIdReturnsSavedOrder()
    {
        var repository = new OrderRepository();
        var order = new Order("ORD-1", "Cliente", 99.90m, "PENDING");

        repository.AddOrder(order);

        Assert.Equal(order, repository.GetOrderById("ORD-1"));
    }

    [Fact]
    public void GetAllOrdersReturnsSnapshotInsteadOfInternalCollection()
    {
        var repository = new OrderRepository();
        repository.AddOrder(new Order("ORD-1", "Cliente", 99.90m, "PENDING"));

        var snapshot = repository.GetAllOrders();

        Assert.Single(snapshot);
        Assert.IsNotType<List<Order>>(snapshot);
        var listView = Assert.IsAssignableFrom<IList<Order>>(snapshot);
        Assert.True(listView.IsReadOnly);
        Assert.Throws<NotSupportedException>(() =>
            listView[0] = new Order("ORD-FIXTURE", "Cliente fictício", 5m, "PENDING"));
        Assert.Equal("ORD-1", snapshot[0].OrderId);
        repository.AddOrder(new Order("ORD-2", "Outro cliente", 20m, "PENDING"));
        Assert.Single(snapshot);
        Assert.Equal(2, repository.GetAllOrders().Count);
    }

    [Fact]
    public void IndexKeepsOrdinalIdsOrderAndEarlierSnapshots()
    {
        var repository = new OrderRepository();
        repository.AddOrder(new Order(" B-2 ", "Cliente", 10m, "PENDING"));
        repository.AddOrder(new Order("b-2", "Cliente", 20m, "PENDING"));
        repository.AddOrder(new Order("A-1", "Cliente", 30m, "PENDING"));
        var before = repository.GetAllOrders();

        Assert.Throws<InvalidOperationException>(
            () => repository.AddOrder(new Order(" B-2 ", "Cliente", 10m, "PENDING")));
        var updated = repository.UpdateOrderStatus(" B-2 ", "CONFIRMED");

        Assert.Equal(updated, repository.GetOrderById("B-2"));
        Assert.Equal("PENDING", repository.GetOrderById("b-2")?.Status);
        Assert.Equal("PENDING", before[0].Status);
        Assert.Equal(new[] { "B-2", "b-2", "A-1" },
            repository.GetAllOrders().Select(order => order.OrderId));
    }

    [Theory]
    [InlineData("", "Cliente", 10, "PENDING")]
    [InlineData("ORD-1", " ", 10, "PENDING")]
    [InlineData("ORD-1", "Cliente", 0, "PENDING")]
    [InlineData("ORD-1", "Cliente", -1, "PENDING")]
    [InlineData("ORD-1", "Cliente", 10, " ")]
    public void AddOrderRejectsInvalidFields(string id, string customer, decimal total, string status)
    {
        var repository = new OrderRepository();

        Assert.ThrowsAny<ArgumentException>(() => repository.AddOrder(new Order(id, customer, total, status)));
    }

    [Theory]
    [InlineData("ORD-\n1", "Cliente Exemplo")]
    [InlineData("ORD-\t1", "Cliente Exemplo")]
    [InlineData("ORD-1", "Cliente\rExemplo")]
    [InlineData("ORD-1", "Cliente\u0085Exemplo")]
    [InlineData("ORD-1", "Cliente\u2028Exemplo")]
    [InlineData("ORD-\u20291", "Cliente Exemplo")]
    public void AddOrderRejectsControlCharactersWithoutCreatingAnOrder(string id, string customer)
    {
        var repository = new OrderRepository();

        Assert.Throws<ArgumentException>(
            () => repository.AddOrder(new Order(id, customer, 10m, "PENDING")));
        Assert.Empty(repository.GetAllOrders());
        Assert.Null(repository.GetOrderById(id));
        Assert.Throws<KeyNotFoundException>(() => repository.GetOrderHistory(id));
    }

    [Fact]
    public void RawInvalidTextCannotCreateOrTransitionOrders()
    {
        var repository = new OrderRepository();
        repository.AddOrder(new Order("FIXTURE", "Pessoa fictícia 🚲", 10m, "PENDING"));
        var before = repository.GetAllOrders();
        var history = repository.GetOrderHistory("FIXTURE");

        foreach (var invalid in new[] { "\tTexto", "Texto\n", "\u0085Texto", "Texto\u2029",
                     "Texto\uD800", "\uDC00Texto" })
        {
            Assert.Throws<ArgumentException>(() =>
                repository.AddOrder(new Order(invalid, "Synthetic", 10m, "PENDING")));
            Assert.Throws<ArgumentException>(() =>
                repository.AddOrder(new Order("NEW", invalid, 10m, "PENDING")));
        }
        Assert.Throws<ArgumentException>(() =>
            repository.AddOrder(new Order("NEW", "Synthetic", 10m, "PENDING\n")));
        Assert.Throws<ArgumentException>(() => repository.UpdateOrderStatus("\tFIXTURE", "CONFIRMED"));
        Assert.Throws<ArgumentException>(() => repository.UpdateOrderStatus("FIXTURE", "CONFIRMED\n"));
        Assert.Throws<ArgumentException>(() => repository.UpdateOrderStatus("FIXTURE", "CONFIRMED", "\tPENDING"));
        Assert.Equal(before, repository.GetAllOrders());
        Assert.Equal(history, repository.GetOrderHistory("FIXTURE"));
        Assert.Null(repository.GetOrderById("NEW"));
        var receipt = repository.AddOrderWithHistory(new Order("  NOVO🚲  ", "  Pessoa fictícia ☀️  ", 2m, " pending "));
        Assert.Equal("NOVO🚲", receipt.Order.OrderId);
        Assert.Equal("Pessoa fictícia ☀️", receipt.Order.CustomerName);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("customer")]
    [InlineData("status")]
    public void RejectsOversizeRawTextWithoutConsumingCapacity(string field)
    {
        var repository = new OrderRepository(capacity: 1);
        // Include a padding-only overflow: normalizing first must not bypass the limit.
        var order = new Order(
            field == "id" ? new string(' ', 80) + "A" : "A",
            field == "customer" ? new string('x', 201) : "Synthetic",
            2m,
            field == "status" ? new string(' ', 26) + "PENDING" : "PENDING");

        Assert.Throws<ArgumentException>(() => repository.AddOrderWithHistory(order));
        Assert.Empty(repository.GetAllOrders());
        Assert.Null(repository.GetOrderById("A"));
        Assert.Throws<KeyNotFoundException>(() => repository.GetOrderHistory("A"));
        Assert.Single(repository.AddOrderWithHistory(new Order("A", "Synthetic", 2m, "PENDING")).History);
    }

    [Fact]
    public void ExactTextBoundsAcceptUnicodeAndPreserveHistory()
    {
        var repository = new OrderRepository();
        var id = new string('x', 78) + "🚲";
        var customer = new string('é', 198) + "🚲";
        var receipt = repository.AddOrderWithHistory(new Order(id, customer, 2m, new string(' ', 25) + "PENDING"));
        Assert.Equal(id, receipt.Order.OrderId);
        Assert.Equal(customer, receipt.Order.CustomerName);
        var updated = repository.UpdateOrderStatusWithHistory(id, new string(' ', 23) + "CONFIRMED", "PENDING");
        Assert.Equal("CONFIRMED", updated.Order.Status);
        Assert.Equal(2, updated.History.Count);
        Assert.Single(receipt.History);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("next")]
    [InlineData("expected")]
    public void OversizeTransitionTextCannotModifyExistingOrder(string field)
    {
        var repository = new OrderRepository();
        var receipt = repository.AddOrderWithHistory(new Order("A", "Synthetic", 2m, "PENDING"));
        Assert.Throws<ArgumentException>(() => repository.UpdateOrderStatusWithHistory(
            field == "id" ? new string(' ', 80) + "A" : "A",
            field == "next" ? new string(' ', 24) + "CONFIRMED" : "CONFIRMED",
            field == "expected" ? new string(' ', 26) + "PENDING" : "PENDING"));
        Assert.Equal(receipt.Order, repository.GetOrderById("A"));
        Assert.Equal(receipt.History, repository.GetOrderHistory("A"));
    }

    [Fact]
    public void AddOrderPreservesOrdinaryTextAfterTrimming()
    {
        var repository = new OrderRepository();

        repository.AddOrder(new Order("  EXEMPLO-1  ", "  Pessoa Fictícia Silva  ", 10m, " pending "));

        var stored = Assert.Single(repository.GetAllOrders());
        Assert.Equal("Pessoa Fictícia Silva", stored.CustomerName);
        Assert.Equal("PENDING", Assert.Single(repository.GetOrderHistory("EXEMPLO-1")).Status);
    }

    [Fact]
    public void AddOrderRejectsDuplicateIds()
    {
        var repository = new OrderRepository();
        var order = new Order("ORD-1", "Cliente", 99.90m, "PENDING");
        repository.AddOrder(order);

        Assert.Throws<InvalidOperationException>(() => repository.AddOrder(order));
    }

    [Fact]
    public void AddOrderTrimsFieldsAndLookupTrimsOrderId()
    {
        var repository = new OrderRepository();
        var order = new Order("  ORD-1  ", "  Cliente  ", 99.90m, "  PENDING  ");

        repository.AddOrder(order);

        Assert.Equal(new Order("ORD-1", "Cliente", 99.90m, "PENDING"), repository.GetOrderById(" ORD-1 "));
    }

    [Fact]
    public void AddOrderRejectsDuplicateIdsAfterTrimming()
    {
        var repository = new OrderRepository();
        repository.AddOrder(new Order("ORD-1", "Cliente", 99.90m, "PENDING"));

        Assert.Throws<InvalidOperationException>(() =>
            repository.AddOrder(new Order(" ORD-1 ", "Outro cliente", 20m, "PENDING")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void GetOrderByIdReturnsNullForBlankIds(string id)
    {
        var repository = new OrderRepository();
        repository.AddOrder(new Order("ORD-1", "Cliente", 99.90m, "PENDING"));

        Assert.Null(repository.GetOrderById(id));
    }

    [Fact]
    public void ConcurrentInsertsForSameIdAllowExactlyOneOrder()
    {
        var repository = new OrderRepository();
        var accepted = 0;
        var duplicates = 0;

        System.Threading.Tasks.Parallel.For(0, 100, _ =>
        {
            try
            {
                repository.AddOrder(new Order("ORD-CONCURRENT", "Cliente", 12m, "PENDING"));
                System.Threading.Interlocked.Increment(ref accepted);
            }
            catch (InvalidOperationException)
            {
                System.Threading.Interlocked.Increment(ref duplicates);
            }
        });

        Assert.Equal(1, accepted);
        Assert.Equal(99, duplicates);
        Assert.Single(repository.GetAllOrders());
    }

    [Fact]
    public void ConcurrentUniqueInsertsProduceConsistentSnapshotsAndLookup()
    {
        var repository = new OrderRepository();
        System.Threading.Tasks.Parallel.For(0, 100, index =>
        {
            repository.AddOrder(new Order($"ORD-{index}", "Cliente", 12m, "PENDING"));
            _ = repository.GetAllOrders();
            _ = repository.GetOrderById($"ORD-{index}");
        });

        Assert.Equal(100, repository.GetAllOrders().Count);
        Assert.NotNull(repository.GetOrderById("ORD-99"));
    }

    [Fact]
    public void DefaultCapacityRejectsTheFirstOrderBeyondLimitWithoutMutatingExistingRecords()
    {
        const int limit = 10_000;
        var repository = new OrderRepository();
        for (var i = 0; i < limit; i++)
            repository.AddOrder(new Order($"FIXTURE-{i}", "Synthetic", 2m, "PENDING"));

        Assert.Equal(limit, repository.GetAllOrders().Count);
        Assert.Throws<OrderCapacityExceededException>(() =>
            repository.AddOrder(new Order("EXTRA", "Synthetic", 2m, "PENDING")));
        Assert.Equal(limit, repository.GetAllOrders().Count);
        Assert.Null(repository.GetOrderById("EXTRA"));
        Assert.Throws<KeyNotFoundException>(() => repository.GetOrderHistory("EXTRA"));
        Assert.Equal("CONFIRMED", repository.UpdateOrderStatus("FIXTURE-0", "CONFIRMED").Status);
        Assert.Equal(2, repository.GetOrderHistory("FIXTURE-0").Count);
    }


    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10_001)]
    public void InvalidCapacityFailsBeforeCreatingCatalog(int capacity) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrderRepository(capacity));

    [Fact]
    public void ConcurrentUniqueInsertsCannotOversubscribeCapacity()
    {
        const int limit = 7;
        const int attempts = 100;
        var repository = new OrderRepository(limit);
        var accepted = new System.Collections.Concurrent.ConcurrentBag<string>();
        var rejected = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.For(0, attempts, i =>
        {
            var id = $"FIXTURE-{i}";
            try
            {
                repository.AddOrderWithHistory(new Order(id, "Synthetic", 2m, "PENDING"));
                accepted.Add(id);
            }
            catch (OrderCapacityExceededException) { rejected.Add(id); }
        });

        Assert.Equal(limit, accepted.Count);
        Assert.Equal(attempts - limit, rejected.Count);
        Assert.Equal(accepted.OrderBy(id => id), repository.GetAllOrders().Select(order => order.OrderId).OrderBy(id => id));
        Assert.All(accepted, id => Assert.Single(repository.GetOrderHistory(id)));
        Assert.All(rejected, id =>
        {
            Assert.Null(repository.GetOrderById(id));
            Assert.Throws<KeyNotFoundException>(() => repository.GetOrderHistory(id));
        });

        var existing = accepted.First();
        Assert.Throws<InvalidOperationException>(() =>
            repository.AddOrder(new Order(existing, "Synthetic", 2m, "PENDING")));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            repository.AddOrder(new Order("INVALID", "Synthetic", 0m, "PENDING")));
        Assert.Equal("CONFIRMED", repository.UpdateOrderStatus(existing, "CONFIRMED").Status);
        Assert.Equal(limit, repository.GetAllOrders().Count);
    }

}
