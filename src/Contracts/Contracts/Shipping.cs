using BuildingBlocks.Contracts;

namespace Contracts.Shipping;

public sealed record ShipmentAddress(string Street, string City, string PostalCode, string Country);

public sealed record ShipmentLine(Guid ProductId, string ProductName, int Quantity);

/// <summary>Create a shipment for a paid order. Idempotent per order.</summary>
[Message("shipping.create-shipment", MessageKind.Command)]
public sealed record CreateShipment(Guid OrderId, Guid CustomerId, ShipmentAddress Address, IReadOnlyList<ShipmentLine> Lines);

[Message("shipping.shipment-created", MessageKind.Event)]
public sealed record ShipmentCreated(Guid OrderId, Guid ShipmentId, string TrackingNumber);
