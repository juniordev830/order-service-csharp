using System;
using System.Text.Json;

namespace OrderService
{
    public class Program
    {
        public static int Main(string[] args)
        {
            const string usage = "Usage: OrderService [--summary | --help]";
            if (args.Length == 1 && args[0] == "--help")
            {
                Console.WriteLine(usage);
                return 0;
            }
            bool summary = args.Length == 1 && args[0] == "--summary";
            if (args.Length != 0 && !summary)
            {
                Console.Error.WriteLine(usage);
                return 2;
            }
            var repository = new OrderRepository();
            repository.AddOrder(new Order("ORD-2026-001", "Alice Smith", 299.99m, "PENDING"));

            var confirmation = repository.UpdateOrderStatusWithHistory("ORD-2026-001", "CONFIRMED", "PENDING");
            var confirmed = confirmation.Order;
            if (!summary) Console.WriteLine($"Order {confirmed.OrderId} ({confirmed.CustomerName}): {confirmed.Status}");

            var shipped = repository.UpdateOrderStatus(confirmed.OrderId, "SHIPPED");
            if (!summary) Console.WriteLine($"Order {shipped.OrderId}: {shipped.Status}");

            var delivered = repository.UpdateOrderStatus(shipped.OrderId, "DELIVERED");
            if (!summary) Console.WriteLine($"Order {delivered.OrderId}: {delivered.Status} (total: {delivered.TotalAmount:C})");
            var report = OrderInsights.Query(repository, page: 0, pageSize: 10);
            if (summary)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    totalOrders = report.TotalOrders,
                    recordedAmount = report.TotalAmount,
                    countsByStatus = report.CountsByStatus
                }));
            }
            else
            {
                Console.WriteLine($"Orders: {report.TotalOrders}; combined value: {report.TotalAmount:C}");
                Console.WriteLine($"Delivered: {report.CountsByStatus["DELIVERED"]}");
            }
            return 0;
        }
    }
}
