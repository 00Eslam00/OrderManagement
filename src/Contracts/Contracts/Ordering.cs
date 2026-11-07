using BuildingBlocks.Contracts;

namespace Contracts.Ordering;

public static class OrderingTopics
{
    /// <summary>Every order's lifecycle, keyed by order id so each order's events stay in order.</summary>
    public const string OrderEvents = "order-events";
}

[Message("ordering.order-placed", MessageKind.Event, Topic = OrderingTopics.OrderEvents)]
public sealed record OrderPlaced(Guid OrderId, Guid CustomerId, decimal TotalAmount, string Currency, int ItemCount, DateTimeOffset PlacedAt);

/// <summary><paramref name="Status"/> is the new order status, e.g. <c>Shipped</c> or <c>Delivered</c>.</summary>
[Message("ordering.order-status-changed", MessageKind.Event, Topic = OrderingTopics.OrderEvents)]
public sealed record OrderStatusChanged(Guid OrderId, Guid CustomerId, string Status, string? Reason, DateTimeOffset ChangedAt);
