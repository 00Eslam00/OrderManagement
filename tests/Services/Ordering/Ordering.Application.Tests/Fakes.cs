using BuildingBlocks.Application.Paging;
using Ordering.Application.Abstractions;
using Ordering.Application.Orders.Queries;
using Ordering.Domain.Orders;

namespace Ordering.Application.Tests;

internal sealed class InMemoryOrderRepository : IOrderRepository
{
    public Dictionary<OrderId, Order> Orders { get; } = [];

    public Task<Order?> GetByIdAsync(OrderId id, CancellationToken cancellationToken = default) =>
        Task.FromResult(Orders.GetValueOrDefault(id));

    public void Add(Order order) => Orders.Add(order.Id, order);
}

internal sealed class InMemoryIdempotencyStore : IIdempotencyStore
{
    public Dictionary<string, IdempotencyRecord> Records { get; } = [];

    public Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult(Records.GetValueOrDefault(key));

    public void Add(IdempotencyRecord record) => Records.Add(record.Key, record);
}

internal sealed class StubOrderQueries : IOrderQueries
{
    public OrderDetailsDto? Details { get; set; }

    public PagedResult<OrderSummaryDto> Page { get; set; } = new([], 1, 20, 0);

    public (Guid CustomerId, int Page, int PageSize)? LastPageRequest { get; private set; }

    public Task<OrderDetailsDto?> GetDetailsAsync(Guid orderId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Details?.Id == orderId ? Details : null);

    public Task<PagedResult<OrderSummaryDto>> GetCustomerOrdersAsync(Guid customerId, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        LastPageRequest = (customerId, page, pageSize);
        return Task.FromResult(Page);
    }
}
