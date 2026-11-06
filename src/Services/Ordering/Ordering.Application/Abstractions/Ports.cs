using BuildingBlocks.Application.Paging;
using BuildingBlocks.Domain;
using Ordering.Application.Orders.Queries;
using Ordering.Domain.Orders;

namespace Ordering.Application.Abstractions;

/// <summary>Write-side persistence for the Order aggregate. Changes are committed by the unit of work.</summary>
public interface IOrderRepository
{
    Task<Order?> GetByIdAsync(OrderId id, CancellationToken cancellationToken = default);

    void Add(Order order);
}

/// <summary>Read side. Returns DTOs straight from storage; never loads aggregates.</summary>
public interface IOrderQueries
{
    Task<OrderDetailsDto?> GetDetailsAsync(Guid orderId, CancellationToken cancellationToken = default);

    Task<PagedResult<OrderSummaryDto>> GetCustomerOrdersAsync(Guid customerId, int page, int pageSize, CancellationToken cancellationToken = default);
}

/// <summary>Remembers the outcome of requests sent with an Idempotency-Key so retries return the same result.</summary>
public interface IIdempotencyStore
{
    Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken = default);

    void Add(IdempotencyRecord record);
}

public sealed record IdempotencyRecord(string Key, string RequestHash, Guid ResultId, DateTimeOffset CreatedAt);

public static class IdempotencyErrors
{
    public static readonly Error KeyReusedWithDifferentRequest = Error.Conflict(
        "Idempotency.KeyReused",
        "This Idempotency-Key was already used for a different request.");
}
