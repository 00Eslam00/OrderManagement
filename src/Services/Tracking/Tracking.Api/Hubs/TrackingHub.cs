using BuildingBlocks.Web;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Tracking.Api.Data;
using Tracking.Api.Domain;

namespace Tracking.Api.Hubs;

public sealed record OrderStatusUpdate(Guid OrderId, string Status, string? Reason, DateTimeOffset At);

public sealed record ShipmentStatusUpdate(Guid OrderId, string TrackingNumber, string Status, DateTimeOffset At);

public sealed record CourierPositionUpdate(Guid OrderId, double Latitude, double Longitude, double Progress, DateTimeOffset At);

public sealed record TimelineEntry(string Kind, string Status, DateTimeOffset At);

/// <summary>Everything known about an order right now: sent when tracking starts, and on every reconnect.</summary>
public sealed record TrackingSnapshot(
    Guid OrderId,
    string? Status,
    string? StatusReason,
    string? TrackingNumber,
    string? ShipmentStatus,
    double? Latitude,
    double? Longitude,
    double? Progress,
    DateTimeOffset? LocationAt,
    IReadOnlyList<TimelineEntry> History)
{
    public static TrackingSnapshot From(TrackedOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return new TrackingSnapshot(
            order.OrderId,
            order.Status,
            order.StatusReason,
            order.TrackingNumber,
            order.ShipmentStatus,
            order.Latitude,
            order.Longitude,
            order.Progress,
            order.LocationAt,
            [.. order.History.Select(h => new TimelineEntry(h.Kind.ToString(), h.Status, h.At))]);
    }
}

/// <summary>Server-to-client calls (strongly typed, so the contract is checked at compile time).</summary>
public interface ITrackingClient
{
    Task OrderStatusChanged(OrderStatusUpdate update);

    Task ShipmentStatusChanged(ShipmentStatusUpdate update);

    Task CourierMoved(CourierPositionUpdate update);
}

/// <summary>
/// Live tracking. A client calls <see cref="Track"/> per order: it is added to that order's group (so every
/// instance's pushes reach it via the backplane) and gets the current snapshot. Requires a valid token (the
/// services' fallback policy); customers may track only their own orders, staff any.
/// </summary>
public sealed class TrackingHub(TrackingDbContext db) : Hub<ITrackingClient>
{
    public static string GroupFor(Guid orderId) => $"order:{orderId}";

    public async Task<TrackingSnapshot> Track(Guid orderId)
    {
        // Join first, then read: an update landing in between is either in the snapshot or pushed afterwards,
        // never lost. Clients apply updates by timestamp, so seeing one twice is harmless.
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(orderId));

        var order = await db.TrackedOrders.AsNoTracking().FirstOrDefaultAsync(o => o.OrderId == orderId);
        if (order is null || !order.IsVisibleTo(new ClaimsCurrentUser(Context.User)))
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupFor(orderId));

            // Same answer whether the order is someone else's or unknown (yet): no probing ids.
            throw new HubException("Order not found.");
        }

        return TrackingSnapshot.From(order);
    }

    public Task Untrack(Guid orderId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupFor(orderId));
}
