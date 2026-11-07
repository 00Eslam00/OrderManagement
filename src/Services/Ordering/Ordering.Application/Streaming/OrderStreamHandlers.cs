using BuildingBlocks.Application.Events;
using BuildingBlocks.Application.Messaging.Integration;
using Ordering.Application.Abstractions;
using Ordering.Domain.Orders;
using DomainEvents = Ordering.Domain.Orders.Events;
using OrderStream = Contracts.Ordering;
using ShipmentStream = Contracts.Shipping;

namespace Ordering.Application.Streaming;

/// <summary>
/// Turns Order domain events into <c>order-events</c> stream events (ADR-0012), via the outbox and therefore in the
/// same transaction as the change: the stream is a complete, ordered history of every order, keyed by order id.
/// </summary>
internal sealed class StreamOrderEvents(IOrderRepository orders, IMessageOutbox outbox)
    : IDomainEventHandler<DomainEvents.OrderPlaced>,
      IDomainEventHandler<DomainEvents.OrderStatusChanged>
{
    public Task Handle(DomainEvents.OrderPlaced domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        var orderId = domainEvent.OrderId.Value;
        outbox.Stream(
            new OrderStream.OrderPlaced(orderId, domainEvent.CustomerId.Value, domainEvent.TotalAmount, domainEvent.Currency, domainEvent.ItemCount, domainEvent.PlacedAt),
            orderId.ToString(),
            orderId);
        return Task.CompletedTask;
    }

    public async Task Handle(DomainEvents.OrderStatusChanged domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        // The order is tracked in this unit of work, so this doesn't hit the database.
        var order = await orders.GetByIdAsync(domainEvent.OrderId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Order {domainEvent.OrderId} changed status but can't be loaded.");

        var orderId = domainEvent.OrderId.Value;
        outbox.Stream(
            new OrderStream.OrderStatusChanged(orderId, order.CustomerId.Value, domainEvent.To.ToString(), domainEvent.Reason, domainEvent.ChangedAt),
            orderId.ToString(),
            orderId);
    }
}

/// <summary>
/// Consumes Shipping's <c>shipment-events</c> stream: when the courier delivers, the order becomes Delivered.
/// Delivery happens after the saga has finished, so it is driven by the stream rather than the saga.
/// </summary>
internal sealed class MarkOrderDelivered(IOrderRepository orders) : IIntegrationMessageHandler<ShipmentStream.ShipmentStatusChanged>
{
    private const string Delivered = "Delivered";

    public async Task Handle(ShipmentStream.ShipmentStatusChanged message, MessageContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (message.Status != Delivered)
        {
            return;
        }

        var order = await orders.GetByIdAsync(new OrderId(message.OrderId), cancellationToken).ConfigureAwait(false);
        switch (order?.Status)
        {
            case null or OrderStatus.Delivered:
                return; // not ours, or already applied
            case OrderStatus.Shipped:
                order.MarkDelivered(message.ChangedAt);
                return;
            default:
                // The delivery overtook the saga's ShipmentCreated (different transports). Throwing makes the stream
                // consumer retry in place, by which time the order is Shipped.
                throw new InvalidOperationException($"Order {message.OrderId} is {order.Status}; it must be Shipped before it can be Delivered.");
        }
    }
}
