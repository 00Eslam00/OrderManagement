using BuildingBlocks.Application.Abstractions;

namespace Tracking.Api.Domain;

public enum TrackingEntryKind
{
    Order,
    Shipment,
}

/// <summary>One step in an order's timeline.</summary>
public sealed record TrackingEntry(TrackingEntryKind Kind, string Status, DateTimeOffset At);

/// <summary>
/// The latest known state of one order for live tracking, built from three Kafka topics. Those topics are consumed
/// concurrently, so events for an order can arrive in any order across them (GPS before OrderPlaced, say). Each
/// fact is therefore applied only if it is newer than what we already hold, and the timeline is kept sorted by
/// event time. Every Apply method returns whether the current state changed (i.e. whether clients need a push).
/// </summary>
public sealed class TrackedOrder
{
    private readonly List<TrackingEntry> _history = [];

    private TrackedOrder(Guid orderId) => OrderId = orderId;

    // For EF Core materialization.
    private TrackedOrder()
    {
    }

    public Guid OrderId { get; private set; }

    /// <summary>Null until an order event names the customer; nobody but staff can track it until then.</summary>
    public Guid? CustomerId { get; private set; }

    public string? Status { get; private set; }

    public string? StatusReason { get; private set; }

    public DateTimeOffset? StatusAt { get; private set; }

    public string? TrackingNumber { get; private set; }

    public string? ShipmentStatus { get; private set; }

    public DateTimeOffset? ShipmentStatusAt { get; private set; }

    public double? Latitude { get; private set; }

    public double? Longitude { get; private set; }

    public double? Progress { get; private set; }

    public DateTimeOffset? LocationAt { get; private set; }

    /// <summary>The timeline in event-time order (the database returns owned rows in key order, not time order).</summary>
    public IReadOnlyList<TrackingEntry> History => [.. _history.OrderBy(h => h.At)];

    /// <summary>
    /// Changes with every update, including timeline-only ones, and is the concurrency token: two instances may
    /// project the same order from different topics at once, and only one may win each round.
    /// </summary>
    public int Version { get; private set; }

    public static TrackedOrder For(Guid orderId) => new(orderId);

    public bool ApplyOrderPlaced(Guid customerId, DateTimeOffset placedAt) =>
        ApplyOrderStatus(customerId, "Pending", reason: null, placedAt);

    public bool ApplyOrderStatus(Guid customerId, string status, string? reason, DateTimeOffset at)
    {
        CustomerId ??= customerId;
        Record(TrackingEntryKind.Order, status, at);

        if (StatusAt is { } current && at <= current)
        {
            return false; // older or duplicate: the timeline has it, the current state doesn't change
        }

        (Status, StatusReason, StatusAt) = (status, reason, at);
        Version++;
        return true;
    }

    public bool ApplyShipmentStatus(string trackingNumber, string status, DateTimeOffset at)
    {
        TrackingNumber ??= trackingNumber;
        Record(TrackingEntryKind.Shipment, status, at);

        if (ShipmentStatusAt is { } current && at <= current)
        {
            return false;
        }

        (ShipmentStatus, ShipmentStatusAt) = (status, at);
        Version++;
        return true;
    }

    public bool ApplyLocation(double latitude, double longitude, double progress, DateTimeOffset at)
    {
        if (LocationAt is { } current && at <= current)
        {
            return false;
        }

        (Latitude, Longitude, Progress, LocationAt) = (latitude, longitude, progress, at);
        Version++;
        return true;
    }

    public bool IsVisibleTo(ICurrentUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.IsStaff() || (CustomerId is { } owner && user.CanAccess(owner));
    }

    private void Record(TrackingEntryKind kind, string status, DateTimeOffset at)
    {
        if (_history.Any(h => h.Kind == kind && h.Status == status))
        {
            return;
        }

        _history.Add(new TrackingEntry(kind, status, at));
        Version++;
    }
}
