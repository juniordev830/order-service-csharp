using System;
using System.Text.Json;

namespace OrderService
{
    public class Program
    {
        public static int Main(string[] args)
        {
            const string usage = "Usage: OrderService [--summary | --help | --serve [port]]";
            if (args.Length == 1 && args[0] == "--help")
            {
                Console.WriteLine(usage);
                return 0;
            }
            if (args.Length is 1 or 2 && args[0] == "--serve")
            {
                int port = 5080;
                if (args.Length == 2 && (!int.TryParse(args[1], out port) || port < 1024 || port > 65535))
                {
                    Console.Error.WriteLine("Invalid local port (1024-65535).");
                    return 2;
                }
                try
                {
                    var app = OrderHttpApi.Create(new OrderRepository(),
                        Environment.GetEnvironmentVariable("ORDER_SERVICE_TOKEN") ?? "", port);
                    Console.WriteLine($"Starting local order API on http://127.0.0.1:{port}");
                    app.Run();
                    return 0;
                }
                catch (ArgumentException)
                {
                    Console.Error.WriteLine("Set ORDER_SERVICE_TOKEN to a non-default visible ASCII token of 32-128 characters.");
                    return 2;
                }
                catch (Exception)
                {
                    Console.Error.WriteLine("Unable to start the local order API.");
                    return 1;
                }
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
