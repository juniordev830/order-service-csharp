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
}
