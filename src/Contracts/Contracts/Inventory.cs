using BuildingBlocks.Contracts;

namespace Contracts.Inventory;

public sealed record StockLine(Guid ProductId, int Quantity);

/// <summary>Reserve every line for an order, all or nothing. Idempotent per order.</summary>
[Message("inventory.reserve-stock", MessageKind.Command)]
public sealed record ReserveStock(Guid OrderId, IReadOnlyList<StockLine> Lines);

/// <summary>Compensation: release whatever is held for the order. Idempotent.</summary>
[Message("inventory.release-stock", MessageKind.Command)]
public sealed record ReleaseStock(Guid OrderId);

/// <summary>The order shipped: consume its reservations and reduce stock on hand.</summary>
[Message("inventory.fulfill-stock", MessageKind.Command)]
public sealed record FulfillStock(Guid OrderId);

[Message("inventory.stock-reserved", MessageKind.Event)]
public sealed record StockReserved(Guid OrderId);

[Message("inventory.stock-reservation-failed", MessageKind.Event)]
public sealed record StockReservationFailed(Guid OrderId, string Code, string Reason);
