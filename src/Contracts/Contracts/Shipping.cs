using BuildingBlocks.Contracts;

namespace Contracts.Shipping;

public sealed record ShipmentAddress(string Street, string City, string PostalCode, string Country);

public sealed record ShipmentLine(Guid ProductId, string ProductName, int Quantity);

/// <summary>Create a shipment for a paid order. Idempotent per order.</summary>
[Message("shipping.create-shipment", MessageKind.Command)]
public sealed record CreateShipment(Guid OrderId, Guid CustomerId, ShipmentAddress Address, IReadOnlyList<ShipmentLine> Lines);

[Message("shipping.shipment-created", MessageKind.Event)]
public sealed record ShipmentCreated(Guid OrderId, Guid ShipmentId, string TrackingNumber);

public static class ShippingTopics
{
    /// <summary>Shipment lifecycle (Created, PickedUp, InTransit, Delivered), keyed by order id. Durable.</summary>
    public const string ShipmentEvents = "shipment-events";

    /// <summary>High-volume courier GPS, keyed by order id. Short retention; a lost point is harmless.</summary>
    public const string ShipmentLocations = "shipment-locations";
}

/// <summary><paramref name="Status"/> is the new shipment status: Created, PickedUp, InTransit or Delivered.</summary>
[Message("shipping.shipment-status-changed", MessageKind.Event, Topic = ShippingTopics.ShipmentEvents)]
public sealed record ShipmentStatusChanged(Guid OrderId, Guid ShipmentId, string TrackingNumber, string Status, DateTimeOffset ChangedAt);

/// <summary><paramref name="Progress"/> runs from 0 (warehouse) to 1 (delivered).</summary>
[Message("shipping.courier-location-updated", MessageKind.Event, Topic = ShippingTopics.ShipmentLocations)]
public sealed record CourierLocationUpdated(Guid OrderId, Guid ShipmentId, double Latitude, double Longitude, double Progress, DateTimeOffset RecordedAt);
