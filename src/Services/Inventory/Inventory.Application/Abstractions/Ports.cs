using BuildingBlocks.Domain;
using Inventory.Application.Stock;
using Inventory.Domain.Stock;

namespace Inventory.Application.Abstractions;

public interface IStockItemRepository
{
    Task<StockItem?> GetAsync(ProductId productId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StockItem>> GetManyAsync(IReadOnlyCollection<ProductId> productIds, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StockItem>> GetByReservationAsync(OrderId orderId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StockItem>> GetWithExpiredReservationsAsync(DateTimeOffset now, int max, CancellationToken cancellationToken = default);

    void Add(StockItem item);
}

public interface IStockQueries
{
    Task<StockItemDto?> GetAsync(Guid productId, CancellationToken cancellationToken = default);
}

/// <summary>Bound from the "Inventory" configuration section.</summary>
public sealed class InventoryOptions
{
    public const string Section = "Inventory";

    /// <summary>How long stock stays held for an order that hasn't been paid or released.</summary>
    public TimeSpan ReservationTtl { get; set; } = TimeSpan.FromMinutes(15);
}

public static class ReservationErrors
{
    public static Error NoneForOrder(OrderId orderId) =>
        Error.NotFound("Reservation.NotFound", $"Order '{orderId}' has no stock reservations.");
}
