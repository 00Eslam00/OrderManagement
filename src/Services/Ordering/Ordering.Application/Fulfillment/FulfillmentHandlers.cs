using BuildingBlocks.Application.Events;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Domain;
using Contracts.Inventory;
using Contracts.Payment;
using Contracts.Shipping;
using Microsoft.Extensions.Options;
using Ordering.Application.Abstractions;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;

namespace Ordering.Application.Fulfillment;

public interface IFulfillmentSagaRepository
{
    Task<OrderFulfillmentSaga?> GetAsync(Guid orderId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OrderFulfillmentSaga>> GetPastDeadlineAsync(DateTimeOffset now, int max, CancellationToken cancellationToken = default);

    void Add(OrderFulfillmentSaga saga);
}

/// <summary>Bound from "Ordering:Fulfillment".</summary>
public sealed class FulfillmentOptions
{
    public const string Section = "Ordering:Fulfillment";

    public TimeSpan StepTimeout { get; set; } = TimeSpan.FromMinutes(2);
}

internal static class SagaOutbox
{
    /// <summary>Writes the saga's pending commands to the outbox, correlated by order id.</summary>
    public static void SendPending(this IMessageOutbox outbox, OrderFulfillmentSaga saga)
    {
        foreach (var command in saga.TakeOutgoing())
        {
            outbox.Send(command, saga.OrderId);
        }
    }
}

/// <summary>Starts the saga in the same transaction that places the order, so no order is ever left without one.</summary>
internal sealed class StartFulfillmentOnOrderPlaced(
    IOrderRepository orders,
    IFulfillmentSagaRepository sagas,
    IMessageOutbox outbox,
    TimeProvider clock,
    IOptions<FulfillmentOptions> options) : IDomainEventHandler<OrderPlaced>
{
    public async Task Handle(OrderPlaced domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        var order = await orders.GetByIdAsync(domainEvent.OrderId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Order {domainEvent.OrderId} raised OrderPlaced but can't be loaded.");

        var saga = OrderFulfillmentSaga.Start(order, clock.GetUtcNow(), options.Value.StepTimeout);
        sagas.Add(saga);
        outbox.SendPending(saga);
    }
}

/// <summary>When the customer cancels, the saga undoes whatever has happened so far (same transaction).</summary>
internal sealed class CompensateCancelledOrder(IFulfillmentSagaRepository sagas, IMessageOutbox outbox, TimeProvider clock)
    : IDomainEventHandler<OrderStatusChanged>
{
    public async Task Handle(OrderStatusChanged domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        if (domainEvent.To != OrderStatus.Cancelled)
        {
            return;
        }

        var saga = await sagas.GetAsync(domainEvent.OrderId.Value, cancellationToken).ConfigureAwait(false);
        if (saga is null)
        {
            return;
        }

        saga.OrderCancelled(clock.GetUtcNow());
        outbox.SendPending(saga);
    }
}

/// <summary>Applies replies from Inventory, Payment and Shipping to the order's saga.</summary>
internal sealed class FulfillmentReplyHandler(
    IOrderRepository orders,
    IFulfillmentSagaRepository sagas,
    IMessageOutbox outbox,
    TimeProvider clock)
    : IIntegrationMessageHandler<StockReserved>,
      IIntegrationMessageHandler<StockReservationFailed>,
      IIntegrationMessageHandler<PaymentAuthorized>,
      IIntegrationMessageHandler<PaymentDeclined>,
      IIntegrationMessageHandler<ShipmentCreated>
{
    public Task Handle(StockReserved message, MessageContext context, CancellationToken cancellationToken) =>
        Step(message.OrderId, (saga, order, now) => saga.Handle(message, order, now), cancellationToken);

    public Task Handle(StockReservationFailed message, MessageContext context, CancellationToken cancellationToken) =>
        Step(message.OrderId, (saga, order, now) => saga.Handle(message, order, now), cancellationToken);

    public Task Handle(PaymentAuthorized message, MessageContext context, CancellationToken cancellationToken) =>
        Step(message.OrderId, (saga, order, now) => saga.Handle(message, order, now), cancellationToken);

    public Task Handle(PaymentDeclined message, MessageContext context, CancellationToken cancellationToken) =>
        Step(message.OrderId, (saga, order, now) => saga.Handle(message, order, now), cancellationToken);

    public Task Handle(ShipmentCreated message, MessageContext context, CancellationToken cancellationToken) =>
        Step(message.OrderId, (saga, order, now) => saga.Handle(message, order, now), cancellationToken);

    private async Task Step(Guid orderId, Action<OrderFulfillmentSaga, Order, DateTimeOffset> apply, CancellationToken cancellationToken)
    {
        var saga = await sagas.GetAsync(orderId, cancellationToken).ConfigureAwait(false);
        var order = saga is null ? null : await orders.GetByIdAsync(new OrderId(orderId), cancellationToken).ConfigureAwait(false);
        if (saga is null || order is null)
        {
            // Not ours (or a stray reply): nothing to correlate with.
            return;
        }

        apply(saga, order, clock.GetUtcNow());
        outbox.SendPending(saga);
    }
}

/// <summary>Run periodically: gives up on sagas whose current step missed its deadline. Returns how many timed out.</summary>
public sealed record TimeOutStalledFulfillments(int BatchSize = 50) : ICommand<int>, IRetryOnConcurrencyConflict;

internal sealed class TimeOutStalledFulfillmentsHandler(
    IOrderRepository orders,
    IFulfillmentSagaRepository sagas,
    IMessageOutbox outbox,
    TimeProvider clock) : ICommandHandler<TimeOutStalledFulfillments, int>
{
    public async Task<Result<int>> Handle(TimeOutStalledFulfillments request, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var stalled = await sagas.GetPastDeadlineAsync(now, request.BatchSize, cancellationToken).ConfigureAwait(false);

        foreach (var saga in stalled)
        {
            var order = await orders.GetByIdAsync(new OrderId(saga.OrderId), cancellationToken).ConfigureAwait(false);
            if (order is not null)
            {
                saga.TimeOut(order, now);
                outbox.SendPending(saga);
            }
        }

        return stalled.Count;
    }
}
