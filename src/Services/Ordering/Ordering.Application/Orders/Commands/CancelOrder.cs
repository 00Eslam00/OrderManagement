using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using FluentValidation;
using Ordering.Application.Abstractions;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.Commands;

public sealed record CancelOrder(Guid OrderId, string Reason) : ICommand, IRetryOnConcurrencyConflict;

internal sealed class CancelOrderValidator : AbstractValidator<CancelOrder>
{
    public CancelOrderValidator()
    {
        RuleFor(x => x.OrderId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
    }
}

/// <summary>Customers cancel their own orders; support staff may cancel any. Others' orders look missing.</summary>
internal sealed class CancelOrderHandler(IOrderRepository orders, TimeProvider clock, ICurrentUser user) : ICommandHandler<CancelOrder>
{
    public async Task<Result> Handle(CancelOrder request, CancellationToken cancellationToken)
    {
        var id = new OrderId(request.OrderId);
        var order = await orders.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);

        return order is null || !user.CanAccess(order.CustomerId.Value)
            ? OrderErrors.NotFound(id)
            : order.Cancel(request.Reason, clock.GetUtcNow());
    }
}
