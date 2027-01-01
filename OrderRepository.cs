using System;
using System.Collections.Generic;
using System.Linq;

namespace OrderService
{
    /// <summary>Creation was rejected because the bounded catalog is full.</summary>
    public sealed class OrderCapacityExceededException : InvalidOperationException
    {
        public OrderCapacityExceededException() : base("The in-memory order catalog is full.") { }
    }

    /// <summary>
    /// Thread-safe, bounded in-memory repository. Status transitions update immutable Order records.
    /// No persistence or distributed coordination is provided.
    /// </summary>
    public class OrderRepository
    {
        private readonly List<Order> _orders = new();
        // The list preserves insertion order; the index is only accessed under _sync.
        private readonly Dictionary<string, int> _positions = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<OrderStatusEvent>> _history = new(StringComparer.Ordinal);
        private readonly object _sync = new();

        public const int DefaultCapacity = 10_000;
        internal const int MaxOrderIdLength = 80;
        internal const int MaxCustomerNameLength = 200;
        internal const int MaxStatusLength = 32;
        private readonly TimeProvider _clock;
        private readonly int _capacity;

        public OrderRepository() : this(TimeProvider.System, DefaultCapacity)
        {
        }

        public OrderRepository(TimeProvider clock) : this(clock, DefaultCapacity)
        {
        }

        public OrderRepository(int capacity) : this(TimeProvider.System, capacity)
        {
        }

        public OrderRepository(TimeProvider clock, int capacity)
        {
            ArgumentNullException.ThrowIfNull(clock);
            if (capacity is < 1 or > DefaultCapacity)
                throw new ArgumentOutOfRangeException(nameof(capacity));
            _clock = clock;
            _capacity = capacity;
        }

        // The graph deliberately excludes backward transitions and terminal-state changes.
        private static readonly IReadOnlyDictionary<string, string[]> AllowedTransitions =
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["PENDING"] = new[] { "CONFIRMED", "CANCELLED" },
                ["CONFIRMED"] = new[] { "SHIPPED", "CANCELLED" },
                ["SHIPPED"] = new[] { "DELIVERED" },
                ["DELIVERED"] = Array.Empty<string>(),
                ["CANCELLED"] = Array.Empty<string>()
            };

        private static string NormalizeStatus(string status)
        {
            ValidateText(status, MaxStatusLength, nameof(status));
            var normalized = status.Trim().ToUpperInvariant();
            if (!AllowedTransitions.ContainsKey(normalized))
                throw new ArgumentException("Unsupported order status", nameof(status));

            return normalized;
        }

        // Inspect the original text before trimming. UTF-16 surrogate pairs
        // are valid (e.g. emoji); a lone code unit would not round-trip in JSON.
        private static void ValidateText(string value, int maxLength, string field)
        {
            // Bound the raw input before whitespace/Unicode scans or normalization.
            if (value is null || value.Length > maxLength || string.IsNullOrWhiteSpace(value))
                throw new ArgumentException($"Text must be nonblank and at most {maxLength} UTF-16 code units.", field);

            for (var index = 0; index < value.Length; index++)
            {
                var character = value[index];
                if (char.IsHighSurrogate(character) && index + 1 < value.Length
                    && char.IsLowSurrogate(value[index + 1]))
                {
                    index++;
                    continue;
                }
                if (char.IsControl(character) || char.IsSurrogate(character)
                    || character is '\u2028' or '\u2029')
                    throw new ArgumentException("Text contains invalid control characters or UTF-16.", field);
            }
        }

        public void AddOrder(Order order)
        {
            if (order is null)
                throw new ArgumentNullException(nameof(order));
            ValidateText(order.OrderId, MaxOrderIdLength, nameof(order));
            ValidateText(order.CustomerName, MaxCustomerNameLength, nameof(order));
            if (order.TotalAmount <= 0)
                throw new ArgumentOutOfRangeException(nameof(order), "Order total must be greater than zero.");
            var normalizedId = order.OrderId.Trim();
            var normalizedCustomer = order.CustomerName.Trim();

            var normalizedOrder = order with
            {
                OrderId = normalizedId,
                CustomerName = normalizedCustomer,
                Status = NormalizeStatus(order.Status)
            };

            lock (_sync)
            {
                if (_positions.ContainsKey(normalizedOrder.OrderId))
                    throw new InvalidOperationException($"An order with ID '{normalizedOrder.OrderId}' already exists.");

                // Keep duplicate detection and admission atomic. A full catalog
                // must not modify any index, order or history, nor evict records.
                if (_orders.Count >= _capacity)
                    throw new OrderCapacityExceededException();

                var occurredAtUtc = _clock.GetUtcNow().ToUniversalTime();
                _positions.Add(normalizedOrder.OrderId, _orders.Count);
                _orders.Add(normalizedOrder);
                _history.Add(normalizedOrder.OrderId, new List<OrderStatusEvent>
                {
                    new(normalizedOrder.OrderId, 1, null, normalizedOrder.Status, occurredAtUtc)
                });
            }
        }

        /// <summary>Returns the creation receipt before another caller can transition the order.</summary>
        public OrderWithHistory AddOrderWithHistory(Order order)
        {
            lock (_sync)
            {
                // AddOrder uses the same reentrant lock and normalizes the ID.
                AddOrder(order);
                return CaptureOrderWithHistory(_orders[_positions[order.OrderId.Trim()]]);
            }
        }

        /// <summary>
        /// Atomically moves an existing order to an allowed state. Repeating the current
        /// status is an idempotent no-op. Unknown IDs and invalid transitions fail.
        /// </summary>
        public Order UpdateOrderStatus(string orderId, string nextStatus) =>
            UpdateStatus(orderId, nextStatus, expectedStatus: null);

        /// <summary>
        /// Updates only if the current state still matches the state observed by the caller.
        /// An outdated state is rejected even when the requested transition would be valid now.
        /// </summary>
        public Order UpdateOrderStatus(string orderId, string nextStatus, string expectedStatus) =>
            UpdateStatus(orderId, nextStatus, NormalizeStatus(expectedStatus));

        /// <summary>Returns a snapshot of the order and history at this update's commit.</summary>
        public OrderWithHistory UpdateOrderStatusWithHistory(string orderId, string nextStatus, string expectedStatus)
        {
            lock (_sync)
            {
                // The reentrant lock remains held until the history has also been copied.
                return CaptureOrderWithHistory(UpdateOrderStatus(orderId, nextStatus, expectedStatus));
            }
        }

        private Order UpdateStatus(string orderId, string nextStatus, string? expectedStatus)
        {
            ValidateText(orderId, MaxOrderIdLength, nameof(orderId));
            var normalizedId = orderId.Trim();
            var normalizedNextStatus = NormalizeStatus(nextStatus);

            lock (_sync)
            {
                if (!_positions.TryGetValue(normalizedId, out var index))
                    throw new KeyNotFoundException($"Order '{normalizedId}' not found.");

                var current = _orders[index];
                if (expectedStatus is not null && !string.Equals(current.Status, expectedStatus, StringComparison.Ordinal))
                    throw new InvalidOperationException($"Order status changed from the expected {expectedStatus} to {current.Status}.");
                if (string.Equals(current.Status, normalizedNextStatus, StringComparison.Ordinal))
                    return current;

                if (!AllowedTransitions[current.Status].Contains(normalizedNextStatus, StringComparer.Ordinal))
                    throw new InvalidOperationException($"Cannot transition order from {current.Status} to {normalizedNextStatus}.");

                var updated = current with { Status = normalizedNextStatus };
                var events = _history[normalizedId];
                var occurredAtUtc = _clock.GetUtcNow().ToUniversalTime();
                var lastOccurredAtUtc = events[^1].OccurredAtUtc;
                // Sequence still breaks ties while the wall clock catches up.
                if (occurredAtUtc < lastOccurredAtUtc)
                    occurredAtUtc = lastOccurredAtUtc;
                events.Add(new OrderStatusEvent(normalizedId, events.Count + 1,
                    current.Status, updated.Status, occurredAtUtc));
                _orders[index] = updated;
                return updated;
            }
        }

        /// <summary>
        /// Returns a detached read-only snapshot of creation and each committed transition.
        /// The sequence is local to the order and to this repository instance.
        /// </summary>
        public IReadOnlyList<OrderStatusEvent> GetOrderHistory(string orderId)
        {
            if (string.IsNullOrWhiteSpace(orderId))
                throw new ArgumentException("Order ID cannot be empty", nameof(orderId));

            lock (_sync)
            {
                if (!_history.TryGetValue(orderId.Trim(), out var events))
                    throw new KeyNotFoundException($"Order '{orderId.Trim()}' not found.");

                return Array.AsReadOnly(events.ToArray());
            }
        }

        /// <summary>Returns the order and its history from the same point in time.</summary>
        public OrderWithHistory? GetOrderWithHistory(string? orderId)
        {
            if (string.IsNullOrWhiteSpace(orderId))
                return null;

            var normalizedId = orderId.Trim();
            lock (_sync)
            {
                if (!_positions.TryGetValue(normalizedId, out var index))
                    return null;
                return CaptureOrderWithHistory(_orders[index]);
            }
        }

        private OrderWithHistory CaptureOrderWithHistory(Order order) =>
            new(order, Array.AsReadOnly(_history[order.OrderId].ToArray()));

        public Order? GetOrderById(string orderId)
        {
            if (string.IsNullOrWhiteSpace(orderId))
                return null;

            lock (_sync)
            {
                return _positions.TryGetValue(orderId.Trim(), out var index) ? _orders[index] : null;
            }
        }

        /// <summary>Counts recorded states at an inclusive instant, without serializing orders.</summary>
        public OrderCountSnapshot CountByStatusAt(DateTimeOffset reference)
        {
            lock (_sync)
            {
                var counts = AllowedTransitions.Keys.ToDictionary(
                    status => status, _ => 0, StringComparer.Ordinal);
                int total = 0;
                foreach (var events in _history.Values)
                {
                    // Event timestamps are nondecreasing. Ties use the later sequence.
                    for (int index = events.Count - 1; index >= 0; index--)
                    {
                        if (events[index].OccurredAtUtc > reference) continue;
                        counts[events[index].Status]++;
                        total++;
                        break;
                    }
                }
                return new OrderCountSnapshot(total,
                    new System.Collections.ObjectModel.ReadOnlyDictionary<string, int>(counts));
            }
        }

        // Return a read-only snapshot detached from the repository's internal list.
        public IReadOnlyList<Order> GetAllOrders()
        {
            lock (_sync)
            {
                return Array.AsReadOnly(_orders.ToArray());
            }
        }
    }
}
