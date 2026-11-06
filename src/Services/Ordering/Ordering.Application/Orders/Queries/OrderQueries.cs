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

internal sealed class GetOrderByIdHandler(IOrderQueries queries) : IQueryHandler<GetOrderById, OrderDetailsDto>
{
    public async Task<Result<OrderDetailsDto>> Handle(GetOrderById request, CancellationToken cancellationToken)
    {
        var details = await queries.GetDetailsAsync(request.OrderId, cancellationToken).ConfigureAwait(false);
        return details is null ? OrderErrors.NotFound(new OrderId(request.OrderId)) : details;
    }
}

public sealed record GetCustomerOrders(Guid CustomerId, int Page = 1, int PageSize = 20) : IQuery<PagedResult<OrderSummaryDto>>;

internal sealed class GetCustomerOrdersValidator : AbstractValidator<GetCustomerOrders>
{
    public GetCustomerOrdersValidator()
    {
        RuleFor(x => x.CustomerId).NotEmpty();
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

internal sealed class GetCustomerOrdersHandler(IOrderQueries queries)
    : IQueryHandler<GetCustomerOrders, PagedResult<OrderSummaryDto>>
{
    public async Task<Result<PagedResult<OrderSummaryDto>>> Handle(GetCustomerOrders request, CancellationToken cancellationToken) =>
        await queries.GetCustomerOrdersAsync(request.CustomerId, request.Page, request.PageSize, cancellationToken).ConfigureAwait(false);
}
