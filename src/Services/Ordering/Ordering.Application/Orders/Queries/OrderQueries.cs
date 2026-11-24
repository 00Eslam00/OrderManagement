using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Application.Paging;
using BuildingBlocks.Domain;
using FluentValidation;
using Ordering.Application.Abstractions;
using Ordering.Application.Orders.Commands;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.Queries;

public sealed record OrderLineDto(Guid ProductId, string ProductName, decimal UnitPrice, int Quantity, decimal LineTotal);

public sealed record OrderDetailsDto(
    Guid Id,
    Guid CustomerId,
    string Status,
    string? StatusReason,
    decimal TotalAmount,
    string Currency,
    ShippingAddressDto ShippingAddress,
    IReadOnlyList<OrderLineDto> Lines,
    DateTimeOffset PlacedAt,
    DateTimeOffset UpdatedAt);

public sealed record OrderSummaryDto(
    Guid Id,
    string Status,
    decimal TotalAmount,
    string Currency,
    int ItemCount,
    DateTimeOffset PlacedAt,
    DateTimeOffset UpdatedAt);

public sealed record GetOrderById(Guid OrderId) : IQuery<OrderDetailsDto>;

/// <summary>Another customer's order is reported as not found, so ids can't be probed.</summary>
internal sealed class GetOrderByIdHandler(IOrderQueries queries, ICurrentUser user) : IQueryHandler<GetOrderById, OrderDetailsDto>
{
    public async Task<Result<OrderDetailsDto>> Handle(GetOrderById request, CancellationToken cancellationToken)
    {
        var details = await queries.GetDetailsAsync(request.OrderId, cancellationToken).ConfigureAwait(false);
        return details is null || !user.CanAccess(details.CustomerId) ? OrderErrors.NotFound(new OrderId(request.OrderId)) : details;
    }
}

/// <param name="CustomerId">Whose orders. Customers may omit it (their own); staff must give it.</param>
public sealed record GetCustomerOrders(Guid? CustomerId, int Page = 1, int PageSize = 20) : IQuery<PagedResult<OrderSummaryDto>>;

internal sealed class GetCustomerOrdersValidator : AbstractValidator<GetCustomerOrders>
{
    public GetCustomerOrdersValidator()
    {
        RuleFor(x => x.CustomerId).NotEqual(Guid.Empty);
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

internal sealed class GetCustomerOrdersHandler(IOrderQueries queries, ICurrentUser user)
    : IQueryHandler<GetCustomerOrders, PagedResult<OrderSummaryDto>>
{
    public async Task<Result<PagedResult<OrderSummaryDto>>> Handle(GetCustomerOrders request, CancellationToken cancellationToken)
    {
        var customerId = request.CustomerId ?? (user.IsStaff() ? null : user.Id);
        if (customerId is null)
        {
            return OrderErrors.CustomerRequired;
        }

        if (!user.CanAccess(customerId.Value))
        {
            return OrderErrors.OtherCustomersOrders;
        }

        return await queries.GetCustomerOrdersAsync(customerId.Value, request.Page, request.PageSize, cancellationToken).ConfigureAwait(false);
    }
}
