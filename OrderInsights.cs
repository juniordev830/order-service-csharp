using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace OrderService
{
    /// <summary>A read-only, point-in-time view over orders already stored in memory.</summary>
    public sealed record OrderQueryResult(
        IReadOnlyList<Order> Items,
        int Page,
        int PageSize,
        int TotalMatching,
        int TotalOrders,
        decimal TotalAmount,
        IReadOnlyDictionary<string, int> CountsByStatus)
    {
        /// <summary>Recorded amount of all matching orders, independent of the page.</summary>
        public decimal MatchingAmount { get; init; }
    }

    /// <summary>
    /// Reporting and pagination over repository snapshots. No database or network.
    /// The summary is computed across all orders even when a status filter is used.
    /// </summary>
    public static class OrderInsights
    {
        private static readonly string[] KnownStatuses =
            { "PENDING", "CONFIRMED", "SHIPPED", "DELIVERED", "CANCELLED" };

        public static OrderQueryResult Query(
            OrderRepository repository,
            string? status = null,
            int page = 0,
            int pageSize = 20) => QueryCore(repository, status, page, pageSize, null);

        /// <summary>Filters page items by an inclusive range of recorded order amounts.</summary>
        public static OrderQueryResult QueryByAmount(
            OrderRepository repository,
            decimal minimumAmount,
            decimal maximumAmount,
            string? status = null,
            int page = 0,
            int pageSize = 20)
        {
            if (minimumAmount < 0m)
                throw new ArgumentOutOfRangeException(nameof(minimumAmount),
                    "Minimum amount must be nonnegative.");
            if (maximumAmount < minimumAmount)
                throw new ArgumentOutOfRangeException(nameof(maximumAmount),
                    "Maximum amount cannot be below the minimum.");

            return QueryCore(repository, status, page, pageSize, (minimumAmount, maximumAmount));
        }

        private static OrderQueryResult QueryCore(
            OrderRepository repository,
            string? status,
            int page,
            int pageSize,
            (decimal Minimum, decimal Maximum)? amountRange)
        {
            if (repository is null)
                throw new ArgumentNullException(nameof(repository));
            if (page < 0)
                throw new ArgumentOutOfRangeException(nameof(page),
                    "Page must be nonnegative.");
            if (pageSize < 1 || pageSize > 100)
                throw new ArgumentOutOfRangeException(nameof(pageSize),
                    "Page size must be from 1 to 100.");
            if (status is not null && string.IsNullOrWhiteSpace(status))
                throw new ArgumentException("Status filter cannot be blank.", nameof(status));

            var normalizedStatus = status?.Trim().ToUpperInvariant();
            if (normalizedStatus != null &&
                !KnownStatuses.Contains(normalizedStatus, StringComparer.Ordinal))
                throw new ArgumentException("Unsupported status filter.", nameof(status));

            // GetAllOrders takes its snapshot under a single repository lock.
            var snapshot = repository.GetAllOrders();
            var counts = KnownStatuses.ToDictionary(
                key => key, _ => 0, StringComparer.Ordinal);
            decimal totalAmount = 0m;
            decimal matchingAmount = 0m;
            var matching = new List<Order>();
            foreach (var order in snapshot)
            {
                counts[order.Status] += 1;
                totalAmount = checked(totalAmount + order.TotalAmount);
                if (normalizedStatus != null && order.Status != normalizedStatus)
                    continue;
                if (amountRange is { } bounds &&
                    (order.TotalAmount < bounds.Minimum || order.TotalAmount > bounds.Maximum))
                    continue;
                matching.Add(order);
                matchingAmount = checked(matchingAmount + order.TotalAmount);
            }

            // Long arithmetic avoids int overflow when requesting large pages.
            long skip = (long)page * pageSize;
            var items = skip >= matching.Count
                ? Array.Empty<Order>()
                : matching.OrderBy(order => order.OrderId, StringComparer.Ordinal)
                    .Skip((int)skip).Take(pageSize).ToArray();

            return new OrderQueryResult(
                Array.AsReadOnly(items),
                page,
                pageSize,
                matching.Count,
                snapshot.Count,
                totalAmount,
                new ReadOnlyDictionary<string, int>(counts))
            {
                MatchingAmount = matchingAmount,
            };
        }
    }
}
