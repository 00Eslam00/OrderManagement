using BuildingBlocks.Application.Paging;
using Microsoft.EntityFrameworkCore;
using Ordering.Application.Abstractions;
using Ordering.Application.Fulfillment;
using Ordering.Application.Orders.Commands;
using Ordering.Application.Orders.Queries;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Persistence;

internal sealed class OrderRepository(OrderingDbContext db) : IOrderRepository
{
    /// <summary>FindAsync checks the change tracker first, so an order added in this unit of work is visible.</summary>
    public async Task<Order?> GetByIdAsync(OrderId id, CancellationToken cancellationToken = default) =>
        await db.Orders.FindAsync([id], cancellationToken).ConfigureAwait(false);

    public void Add(Order order) => db.Orders.Add(order);
}

internal sealed class FulfillmentSagaRepository(OrderingDbContext db) : IFulfillmentSagaRepository
{
    public async Task<OrderFulfillmentSaga?> GetAsync(Guid orderId, CancellationToken cancellationToken = default) =>
        await db.Fulfillments.FindAsync([orderId], cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<OrderFulfillmentSaga>> GetPastDeadlineAsync(DateTimeOffset now, int max, CancellationToken cancellationToken = default) =>
        await db.Fulfillments
            .Where(s => s.DeadlineAt != null && s.DeadlineAt <= now)
            .OrderBy(s => s.DeadlineAt)
            .Take(max)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public void Add(OrderFulfillmentSaga saga) => db.Fulfillments.Add(saga);
}

internal sealed class IdempotencyStore(OrderingDbContext db) : IIdempotencyStore
{
    public async Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken = default) =>
        await db.IdempotencyRecords.FindAsync([key], cancellationToken).ConfigureAwait(false);

    public void Add(IdempotencyRecord record) => db.IdempotencyRecords.Add(record);
}

internal sealed class OrderQueries(OrderingDbContext db) : IOrderQueries
{
    public async Task<OrderDetailsDto?> GetDetailsAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var id = new OrderId(orderId);
        var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, cancellationToken).ConfigureAwait(false);
        if (order is null)
        {
            return null;
        }

        var address = order.ShippingAddress;
        return new OrderDetailsDto(
            order.Id.Value,
            order.CustomerId.Value,
            order.Status.ToString(),
            order.StatusReason,
            order.Total.Amount,
            order.Total.Currency,
            new ShippingAddressDto(address.Street, address.City, address.PostalCode, address.Country),
            [.. order.Lines.Select(l => new OrderLineDto(l.ProductId.Value, l.ProductName, l.UnitPrice.Amount, l.Quantity.Value, l.LineTotal.Amount))],
            order.PlacedAt,
            order.UpdatedAt);
    }

    public async Task<PagedResult<OrderSummaryDto>> GetCustomerOrdersAsync(Guid customerId, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var query = db.OrderSummaries.AsNoTracking().Where(s => s.CustomerId == customerId);

        var total = await query.CountAsync(cancellationToken).ConfigureAwait(false);
        var items = await query
            .OrderByDescending(s => s.PlacedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(s => new OrderSummaryDto(s.OrderId, s.Status, s.TotalAmount, s.Currency, s.ItemCount, s.PlacedAt, s.UpdatedAt))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new PagedResult<OrderSummaryDto>(items, page, pageSize, total);
    }
}
