using BuildingBlocks.Application.Messaging.Integration;
using Microsoft.AspNetCore.SignalR;
using Tracking.Api.Data;
using Tracking.Api.Domain;
using Tracking.Api.Hubs;
using OrderStream = Contracts.Ordering;
using ShipmentStream = Contracts.Shipping;

namespace Tracking.Api.Projection;

/// <summary>
/// Consumes order-events, shipment-events and shipment-locations (consumer group "tracking") into the
/// <see cref="TrackedOrder"/> projection and pushes what changed to the order's SignalR group.
/// <para>
/// Runs inside the inbox transaction, so the projection updates exactly once per event. Pushes go out before that
/// transaction commits; if it then rolls back, the event is retried and pushed again. Every update carries its
/// event time, so a repeated or late push can't move a client backwards: pushes are at-least-once and idempotent.
/// </para>
/// </summary>
internal sealed class TrackingProjection(
    TrackingDbContext db,
    IHubContext<TrackingHub, ITrackingClient> hub,
    LocationPushThrottle throttle)
    : IIntegrationMessageHandler<OrderStream.OrderPlaced>,
      IIntegrationMessageHandler<OrderStream.OrderStatusChanged>,
      IIntegrationMessageHandler<ShipmentStream.ShipmentStatusChanged>,
      IIntegrationMessageHandler<ShipmentStream.CourierLocationUpdated>
{
    public async Task Handle(OrderStream.OrderPlaced message, MessageContext context, CancellationToken cancellationToken)
    {
        var order = await LoadAsync(message.OrderId, cancellationToken);
        if (order.ApplyOrderPlaced(message.CustomerId, message.PlacedAt))
        {
            await Group(message.OrderId).OrderStatusChanged(new OrderStatusUpdate(message.OrderId, "Pending", null, message.PlacedAt));
        }
    }

    public async Task Handle(OrderStream.OrderStatusChanged message, MessageContext context, CancellationToken cancellationToken)
    {
        var order = await LoadAsync(message.OrderId, cancellationToken);
        if (order.ApplyOrderStatus(message.CustomerId, message.Status, message.Reason, message.ChangedAt))
        {
            await Group(message.OrderId).OrderStatusChanged(new OrderStatusUpdate(message.OrderId, message.Status, message.Reason, message.ChangedAt));
        }
    }

    public async Task Handle(ShipmentStream.ShipmentStatusChanged message, MessageContext context, CancellationToken cancellationToken)
    {
        var order = await LoadAsync(message.OrderId, cancellationToken);
        if (order.ApplyShipmentStatus(message.TrackingNumber, message.Status, message.ChangedAt))
        {
            await Group(message.OrderId).ShipmentStatusChanged(
                new ShipmentStatusUpdate(message.OrderId, message.TrackingNumber, message.Status, message.ChangedAt));
        }
    }

    public async Task Handle(ShipmentStream.CourierLocationUpdated message, MessageContext context, CancellationToken cancellationToken)
    {
        var order = await LoadAsync(message.OrderId, cancellationToken);
        if (order.ApplyLocation(message.Latitude, message.Longitude, message.Progress, message.RecordedAt)
            && throttle.ShouldPush(message.OrderId, message.Progress))
        {
            await Group(message.OrderId).CourierMoved(
                new CourierPositionUpdate(message.OrderId, message.Latitude, message.Longitude, message.Progress, message.RecordedAt));
        }
    }

    private ITrackingClient Group(Guid orderId) => hub.Clients.Group(TrackingHub.GroupFor(orderId));

    private async Task<TrackedOrder> LoadAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var order = await db.TrackedOrders.FindAsync([orderId], cancellationToken);
        if (order is null)
        {
            order = TrackedOrder.For(orderId);
            db.TrackedOrders.Add(order);
        }

        return order;
    }
}
