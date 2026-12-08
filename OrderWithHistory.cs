namespace OrderService;

/// <summary>An order and its read-only status history from a single repository snapshot.</summary>
public sealed record OrderWithHistory(Order Order, IReadOnlyList<OrderStatusEvent> History);
