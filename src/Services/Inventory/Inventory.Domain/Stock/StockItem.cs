using BuildingBlocks.Domain;
using Inventory.Domain.Stock.Events;

namespace Inventory.Domain.Stock;

/// <summary>Stock held for an order until it ships, is released, or expires.</summary>
public sealed class StockReservation
{
    internal StockReservation(OrderId orderId, int quantity, DateTimeOffset reservedAt, DateTimeOffset expiresAt)
    {
        OrderId = orderId;
        Quantity = quantity;
        ReservedAt = reservedAt;
        ExpiresAt = expiresAt;
    }

    // For EF Core materialization.
    private StockReservation()
    {
    }

    public OrderId OrderId { get; private set; }

    public int Quantity { get; private set; }

    public DateTimeOffset ReservedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }
}

/// <summary>
/// Stock for one product. Invariant: reserved never exceeds on hand, so stock can't be oversold.
/// <see cref="Version"/> changes on every state change and is the optimistic-concurrency token: adding a
/// reservation inserts a child row only, so without it two concurrent reservations could both succeed.
/// </summary>
public sealed class StockItem : AggregateRoot<ProductId>
{
    private readonly List<StockReservation> _reservations = [];

    private StockItem(ProductId id, int quantityOnHand, DateTimeOffset now)
        : base(id)
    {
        QuantityOnHand = quantityOnHand;
        UpdatedAt = now;
    }

    // For EF Core materialization.
    private StockItem()
        : base(default)
    {
    }

    public int QuantityOnHand { get; private set; }

    public int QuantityReserved => _reservations.Sum(r => r.Quantity);

    public int QuantityAvailable => QuantityOnHand - QuantityReserved;

    public IReadOnlyList<StockReservation> Reservations => _reservations.AsReadOnly();

    public int Version { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static Result<StockItem> Create(ProductId productId, int initialQuantity, DateTimeOffset now) =>
        initialQuantity < 0
            ? StockErrors.NegativeQuantity
            : new StockItem(productId, initialQuantity, now);

    public Result Restock(int quantity, DateTimeOffset now)
    {
        if (quantity <= 0)
        {
            return StockErrors.QuantityNotPositive;
        }

        QuantityOnHand += quantity;
        Touch(now);
        Raise(new StockRestocked(Id, quantity, QuantityOnHand));
        return Result.Success();
    }

    /// <summary>Idempotent per order: repeating the same reservation succeeds without changing anything.</summary>
    public Result Reserve(OrderId orderId, int quantity, DateTimeOffset now, TimeSpan timeToLive)
    {
        if (quantity <= 0)
        {
            return StockErrors.QuantityNotPositive;
        }

        var existing = Find(orderId);
        if (existing is not null)
        {
            return existing.Quantity == quantity ? Result.Success() : StockErrors.ReservationMismatch(Id, orderId);
        }

        if (quantity > QuantityAvailable)
        {
            return StockErrors.Insufficient(Id, quantity, QuantityAvailable);
        }

        var reservation = new StockReservation(orderId, quantity, now, now + timeToLive);
        _reservations.Add(reservation);
        Touch(now);
        Raise(new StockReserved(Id, orderId, quantity, reservation.ExpiresAt));
        return Result.Success();
    }

    /// <summary>Idempotent: releasing a reservation that doesn't exist succeeds, so compensations can be retried.</summary>
    public Result Release(OrderId orderId, DateTimeOffset now)
    {
        var reservation = Find(orderId);
        if (reservation is null)
        {
            return Result.Success();
        }

        _reservations.Remove(reservation);
        Touch(now);
        Raise(new StockReleased(Id, orderId, reservation.Quantity));
        return Result.Success();
    }

    /// <summary>The reserved goods leave the warehouse: on hand goes down and the reservation is consumed.</summary>
    public Result Fulfill(OrderId orderId, DateTimeOffset now)
    {
        var reservation = Find(orderId);
        if (reservation is null)
        {
            return StockErrors.ReservationNotFound(Id, orderId);
        }

        _reservations.Remove(reservation);
        QuantityOnHand -= reservation.Quantity;
        Touch(now);
        Raise(new StockFulfilled(Id, orderId, reservation.Quantity, QuantityOnHand));
        return Result.Success();
    }

    /// <returns>How many reservations expired.</returns>
    public int ExpireReservations(DateTimeOffset now)
    {
        var expired = _reservations.Where(r => r.ExpiresAt <= now).ToList();
        if (expired.Count == 0)
        {
            return 0;
        }

        foreach (var reservation in expired)
        {
            _reservations.Remove(reservation);
            Raise(new StockReservationExpired(Id, reservation.OrderId, reservation.Quantity));
        }

        Touch(now);
        return expired.Count;
    }

    private StockReservation? Find(OrderId orderId) => _reservations.Find(r => r.OrderId == orderId);

    private void Touch(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now;
    }
}
