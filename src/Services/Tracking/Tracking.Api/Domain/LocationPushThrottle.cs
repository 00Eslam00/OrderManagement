using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace Tracking.Api.Domain;

/// <summary>Bound from "Tracking".</summary>
public sealed class TrackingOptions
{
    public const string Section = "Tracking";

    /// <summary>Courier positions are pushed to watchers at most this often per order (the projection always updates).</summary>
    public TimeSpan MinLocationPushInterval { get; set; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Limits courier-position pushes per order, so a chatty GPS feed doesn't flood browsers. The arrival (progress 1)
/// always goes out. State is per process; with several Tracking instances each throttles the events it consumes.
/// </summary>
public sealed class LocationPushThrottle(TimeProvider clock, IOptions<TrackingOptions> options)
{
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastPush = new();

    public bool ShouldPush(Guid orderId, double progress)
    {
        var now = clock.GetUtcNow();
        if (progress >= 1)
        {
            _lastPush.TryRemove(orderId, out _);
            return true;
        }

        if (_lastPush.TryGetValue(orderId, out var last) && now - last < options.Value.MinLocationPushInterval)
        {
            return false;
        }

        _lastPush[orderId] = now;
        return true;
    }
}
