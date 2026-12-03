using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Tracking.Api.Domain;
using TestSupport;

namespace Tracking.Tests;

public sealed class TrackedOrderTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Customer = Guid.NewGuid();

    private static TrackedOrder Placed()
    {
        var order = TrackedOrder.For(Guid.NewGuid());
        order.ApplyOrderPlaced(Customer, T0);
        return order;
    }

    [Fact]
    public void A_placed_order_starts_pending_and_belongs_to_its_customer()
    {
        var order = Placed();

        order.Status.ShouldBe("Pending");
        order.CustomerId.ShouldBe(Customer);
        order.History.ShouldHaveSingleItem().ShouldBe(new TrackingEntry(TrackingEntryKind.Order, "Pending", T0));
    }

    [Fact]
    public void Newer_statuses_move_the_order_forward()
    {
        var order = Placed();

        order.ApplyOrderStatus(Customer, "StockReserved", null, T0.AddSeconds(1)).ShouldBeTrue();
        order.ApplyOrderStatus(Customer, "Paid", null, T0.AddSeconds(2)).ShouldBeTrue();

        order.Status.ShouldBe("Paid");
        order.History.Select(h => h.Status).ShouldBe(["Pending", "StockReserved", "Paid"]);
    }

    [Fact]
    public void A_late_older_status_lands_in_the_timeline_without_moving_the_order_back()
    {
        var order = Placed();
        order.ApplyOrderStatus(Customer, "Paid", null, T0.AddSeconds(2));

        var changed = order.ApplyOrderStatus(Customer, "StockReserved", null, T0.AddSeconds(1));

        changed.ShouldBeFalse(); // nothing new to tell clients about the current state
        order.Status.ShouldBe("Paid");
        order.History.Select(h => h.Status).ShouldBe(["Pending", "StockReserved", "Paid"]); // sorted by time
    }

    [Fact]
    public void Duplicate_events_change_nothing()
    {
        var order = Placed();
        order.ApplyOrderStatus(Customer, "Paid", null, T0.AddSeconds(2));

        order.ApplyOrderStatus(Customer, "Paid", null, T0.AddSeconds(2)).ShouldBeFalse();
        order.History.Count(h => h.Status == "Paid").ShouldBe(1);
    }

    [Fact]
    public void Status_and_courier_events_that_arrive_before_the_order_is_known_are_kept()
    {
        // Three topics are consumed concurrently, so OrderPlaced is not guaranteed to arrive first.
        var order = TrackedOrder.For(Guid.NewGuid());

        order.ApplyLocation(30.05, 31.24, 0.2, T0.AddMinutes(3)).ShouldBeTrue();
        order.ApplyOrderStatus(Customer, "Shipped", null, T0.AddMinutes(2)).ShouldBeTrue();
        order.ApplyOrderPlaced(Customer, T0).ShouldBeFalse(); // older than what we know

        order.CustomerId.ShouldBe(Customer);
        order.Status.ShouldBe("Shipped");
        order.Progress.ShouldBe(0.2);
        order.History.Select(h => h.Status).ShouldBe(["Pending", "Shipped"]);
    }

    [Fact]
    public void Shipment_statuses_and_tracking_number_are_tracked_separately()
    {
        var order = Placed();

        order.ApplyShipmentStatus("OMS261124ABCD2345", "PickedUp", T0.AddMinutes(1)).ShouldBeTrue();
        order.ApplyShipmentStatus("OMS261124ABCD2345", "Created", T0.AddSeconds(30)).ShouldBeFalse();

        order.TrackingNumber.ShouldBe("OMS261124ABCD2345");
        order.ShipmentStatus.ShouldBe("PickedUp");
        order.History.Where(h => h.Kind == TrackingEntryKind.Shipment).Select(h => h.Status).ShouldBe(["Created", "PickedUp"]);
    }

    [Fact]
    public void Only_newer_positions_move_the_courier()
    {
        var order = Placed();

        order.ApplyLocation(30.05, 31.24, 0.5, T0.AddMinutes(2)).ShouldBeTrue();
        order.ApplyLocation(30.04, 31.23, 0.4, T0.AddMinutes(1)).ShouldBeFalse();

        (order.Latitude, order.Longitude, order.Progress).ShouldBe((30.05, 31.24, 0.5));
    }

    [Fact]
    public void Customers_see_only_their_own_orders_and_staff_see_all()
    {
        var order = Placed();

        order.IsVisibleTo(TestCurrentUser.Customer(Customer)).ShouldBeTrue();
        order.IsVisibleTo(TestCurrentUser.Customer(Guid.NewGuid())).ShouldBeFalse();
        order.IsVisibleTo(TestCurrentUser.Support()).ShouldBeTrue();
        TrackedOrder.For(Guid.NewGuid()).IsVisibleTo(TestCurrentUser.Customer(Customer)).ShouldBeFalse(); // owner unknown yet
    }
}

public sealed class LocationPushThrottleTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero));
    private readonly LocationPushThrottle _throttle;

    public LocationPushThrottleTests() =>
        _throttle = new LocationPushThrottle(_clock, Options.Create(new TrackingOptions { MinLocationPushInterval = TimeSpan.FromSeconds(1) }));

    [Fact]
    public void Pushes_at_most_one_position_per_interval_per_order()
    {
        var order = Guid.NewGuid();
        var other = Guid.NewGuid();

        _throttle.ShouldPush(order, 0.1).ShouldBeTrue();
        _throttle.ShouldPush(order, 0.2).ShouldBeFalse();
        _throttle.ShouldPush(other, 0.1).ShouldBeTrue(); // independent per order

        _clock.Advance(TimeSpan.FromSeconds(1));
        _throttle.ShouldPush(order, 0.3).ShouldBeTrue();
    }

    [Fact]
    public void The_arrival_is_always_pushed()
    {
        var order = Guid.NewGuid();
        _throttle.ShouldPush(order, 0.9).ShouldBeTrue();

        _throttle.ShouldPush(order, 1.0).ShouldBeTrue();
    }
}
