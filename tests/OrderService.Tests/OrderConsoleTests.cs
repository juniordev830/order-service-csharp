using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace OrderService.Tests
{
    public class OrderConsoleTests
    {
        private static async Task<(int Code, string Output, string Error)> Run(params string[] args)
        {
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
            };
            start.ArgumentList.Add("exec");
            start.ArgumentList.Add("--runtimeconfig");
            start.ArgumentList.Add(Path.ChangeExtension(typeof(OrderConsoleTests).Assembly.Location, "runtimeconfig.json"));
            start.ArgumentList.Add(typeof(OrderRepository).Assembly.Location);
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
            catch (TimeoutException) { if (!process.HasExited) process.Kill(entireProcessTree: true); throw; }
            return (process.ExitCode, await output, await error);
        }

        [Fact]
        public async Task SummaryDoesNotPrintCustomerOrOrderIdentifiers()
        {
            var result = await Run("--summary");
            Assert.Equal(0, result.Code);
            Assert.Empty(result.Error);
            using var json = JsonDocument.Parse(result.Output);
            var root = json.RootElement;
            Assert.Equal(1, root.GetProperty("totalOrders").GetInt32());
            Assert.Equal(299.99m, root.GetProperty("recordedAmount").GetDecimal());
            Assert.Equal(1, root.GetProperty("countsByStatus").GetProperty("DELIVERED").GetInt32());
            Assert.DoesNotContain("Alice", result.Output);
            Assert.DoesNotContain("ORD-", result.Output);
        }

        [Fact]
        public async Task HelpAndLegacyDemoKeepTheirContracts()
        {
            var help = await Run("--help");
            Assert.Equal(0, help.Code);
            Assert.Contains("--summary", help.Output);
            Assert.DoesNotContain("ORD-", help.Output);
            var demo = await Run();
            Assert.Equal(0, demo.Code);
            Assert.Contains("CONFIRMED", demo.Output);
            Assert.Contains("SHIPPED", demo.Output);
            Assert.Contains("DELIVERED", demo.Output);
            Assert.Contains("Delivered: 1", demo.Output);
        }

        [Fact]
        public async Task UnknownArgumentsFailWithoutRunningDemo()
        {
            var result = await Run("--other");
            Assert.Equal(2, result.Code);
            Assert.Empty(result.Output);
            Assert.Contains("--summary", result.Error);
        }
    }
}
