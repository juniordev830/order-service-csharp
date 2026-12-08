using System;

namespace OrderService
{
    public class Program
    {
        public static void Main(string[] args)
        {
            var repository = new OrderRepository();
            repository.AddOrder(new Order("ORD-2026-001", "Alice Smith", 299.99m, "PENDING"));

            var confirmation = repository.UpdateOrderStatusWithHistory("ORD-2026-001", "CONFIRMED", "PENDING");
            var confirmed = confirmation.Order;
            Console.WriteLine($"Order {confirmed.OrderId} ({confirmed.CustomerName}): {confirmed.Status}");

            var shipped = repository.UpdateOrderStatus(confirmed.OrderId, "SHIPPED");
            Console.WriteLine($"Order {shipped.OrderId}: {shipped.Status}");

            var delivered = repository.UpdateOrderStatus(shipped.OrderId, "DELIVERED");
            Console.WriteLine($"Order {delivered.OrderId}: {delivered.Status} (total: {delivered.TotalAmount:C})");
            var report = OrderInsights.Query(repository, page: 0, pageSize: 10);
            Console.WriteLine($"Orders: {report.TotalOrders}; combined value: {report.TotalAmount:C}");
            Console.WriteLine($"Delivered: {report.CountsByStatus["DELIVERED"]}");

        }
    }
}
