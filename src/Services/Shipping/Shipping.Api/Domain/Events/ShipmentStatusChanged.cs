using BuildingBlocks.Domain;

namespace Shipping.Api.Domain.Events;

public sealed record ShipmentStatusChanged(
    Guid ShipmentId,
    Guid OrderId,
    string TrackingNumber,
    ShipmentStatus Status,
    DateTimeOffset ChangedAt) : DomainEvent;
