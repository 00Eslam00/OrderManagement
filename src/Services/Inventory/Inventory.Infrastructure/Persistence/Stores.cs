using Inventory.Application.Abstractions;
using Inventory.Application.Stock;
using Inventory.Domain.Stock;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Persistence;

internal sealed class StockItemRepository(InventoryDbContext db) : IStockItemRepository
{
    public Task<StockItem?> GetAsync(ProductId productId, CancellationToken cancellationToken = default) =>
        db.StockItems.FirstOrDefaultAsync(s => s.Id == productId, cancellationToken);

    public async Task<IReadOnlyList<StockItem>> GetManyAsync(IReadOnlyCollection<ProductId> productIds, CancellationToken cancellationToken = default) =>
        await db.StockItems.Where(s => productIds.Contains(s.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<StockItem>> GetByReservationAsync(OrderId orderId, CancellationToken cancellationToken = default) =>
        await db.StockItems.Where(s => s.Reservations.Any(r => r.OrderId == orderId)).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<StockItem>> GetWithExpiredReservationsAsync(DateTimeOffset now, int max, CancellationToken cancellationToken = default) =>
        await db.StockItems
            .Where(s => s.Reservations.Any(r => r.ExpiresAt <= now))
            .OrderBy(s => s.Id)
            .Take(max)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public void Add(StockItem item) => db.StockItems.Add(item);
}

internal sealed class StockQueries(InventoryDbContext db) : IStockQueries
{
    public async Task<StockItemDto?> GetAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var id = new ProductId(productId);
        var item = await db.StockItems.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, cancellationToken).ConfigureAwait(false);

        return item is null
            ? null
            : new StockItemDto(
                item.Id.Value,
                item.QuantityOnHand,
                item.QuantityReserved,
                item.QuantityAvailable,
                [.. item.Reservations.OrderBy(r => r.ReservedAt).Select(r => new ReservationDto(r.OrderId.Value, r.Quantity, r.ReservedAt, r.ExpiresAt))],
                item.UpdatedAt);
    }
}
