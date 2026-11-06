using BuildingBlocks.Domain;

namespace Inventory.Domain.Stock.Events;

public sealed record StockRestocked(ProductId ProductId, int Quantity, int QuantityOnHand) : DomainEvent;

public sealed record StockReserved(ProductId ProductId, OrderId OrderId, int Quantity, DateTimeOffset ExpiresAt) : DomainEvent;

public sealed record StockReleased(ProductId ProductId, OrderId OrderId, int Quantity) : DomainEvent;

public sealed record StockReservationExpired(ProductId ProductId, OrderId OrderId, int Quantity) : DomainEvent;

public sealed record StockFulfilled(ProductId ProductId, OrderId OrderId, int Quantity, int QuantityOnHand) : DomainEvent;
