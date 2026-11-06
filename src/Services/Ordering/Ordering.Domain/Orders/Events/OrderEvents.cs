using BuildingBlocks.Domain;

namespace Ordering.Domain.Orders.Events;

/// <summary>Carries a snapshot so projections don't need to reload the aggregate.</summary>
public sealed record OrderPlaced(
    OrderId OrderId,
    CustomerId CustomerId,
    decimal TotalAmount,
    string Currency,
    int ItemCount,
    DateTimeOffset PlacedAt) : DomainEvent;

public sealed record OrderStatusChanged(
    OrderId OrderId,
    OrderStatus From,
    OrderStatus To,
    string? Reason,
    DateTimeOffset ChangedAt) : DomainEvent;
