using BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Shipping.Api.Courier;
using Shipping.Api.Data;
using Shipping.Api.Domain;
using Shipping.Api.Domain.Events;
using ShipmentStream = Contracts.Shipping;

namespace Shipping.Tests;

public sealed class CourierJourneyTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly DeliveryAddress Address = new("1 Main St", "Cairo", "11511", "EG");

    private static Shipment NewShipment(DeliveryAddress? address = null)
    {
        var shipment = Shipment.Create(Guid.NewGuid(), Guid.NewGuid(), address ?? Address, [new ShipmentItem(Guid.NewGuid(), "Keyboard", 1)], "OMS261107ABCD2345", Now).Value;
        return shipment;
    }

    private static ShipmentStatusChanged LastStatusEvent(Shipment shipment) =>
        shipment.DomainEvents.OfType<ShipmentStatusChanged>().Last();

    [Fact]
    public void A_new_shipment_waits_at_the_warehouse_with_a_planned_route()
    {
        var shipment = NewShipment();

        shipment.Status.ShouldBe(ShipmentStatus.Created);
        shipment.Progress.ShouldBe(0);
        (shipment.CurrentLatitude, shipment.CurrentLongitude).ShouldBe((Warehouse.Latitude, Warehouse.Longitude));
        LastStatusEvent(shipment).Status.ShouldBe(ShipmentStatus.Created);

        var distanceKm = Geo.DistanceKm(Warehouse.Latitude, Warehouse.Longitude, shipment.DestinationLatitude, shipment.DestinationLongitude);
        distanceKm.ShouldBeInRange(2, 20);
    }

    [Fact]
    public void The_destination_is_derived_deterministically_from_the_address()
    {
        var a = NewShipment(new DeliveryAddress("10 Nile St", "Giza", "12511", "EG"));
        var b = NewShipment(new DeliveryAddress("10 Nile St", "Giza", "12511", "EG"));
        var other = NewShipment(new DeliveryAddress("99 Other Rd", "Giza", "12511", "EG"));

        (a.DestinationLatitude, a.DestinationLongitude).ShouldBe((b.DestinationLatitude, b.DestinationLongitude));
        (a.DestinationLatitude, a.DestinationLongitude).ShouldNotBe((other.DestinationLatitude, other.DestinationLongitude));
    }

    [Fact]
    public void The_courier_picks_up_then_drives_to_the_destination_and_delivers()
    {
        var shipment = NewShipment();
        shipment.ClearDomainEvents();

        shipment.PickUp(Now.AddMinutes(1)).IsSuccess.ShouldBeTrue();
        shipment.Status.ShouldBe(ShipmentStatus.PickedUp);

        var remaining = new List<double>();
        while (shipment.Status != ShipmentStatus.Delivered)
        {
            shipment.Advance(0.25, Now.AddMinutes(2)).IsSuccess.ShouldBeTrue();
            remaining.Add(Geo.DistanceKm(shipment.CurrentLatitude, shipment.CurrentLongitude, shipment.DestinationLatitude, shipment.DestinationLongitude));
        }

        remaining.Count.ShouldBe(4);
        remaining.ShouldBe(remaining.OrderDescending()); // always getting closer
        remaining[^1].ShouldBe(0, tolerance: 0.001);
        shipment.Progress.ShouldBe(1);
        shipment.DeliveredAt.ShouldBe(Now.AddMinutes(2));

        // One event per status, in order; moving within InTransit raises none.
        shipment.DomainEvents.OfType<ShipmentStatusChanged>().Select(e => e.Status)
            .ShouldBe([ShipmentStatus.PickedUp, ShipmentStatus.InTransit, ShipmentStatus.Delivered]);
    }

    [Fact]
    public void Steps_out_of_order_are_rejected()
    {
        var shipment = NewShipment();

        shipment.Advance(0.5, Now).Error.ShouldBe(ShipmentErrors.NotPickedUp);
        shipment.PickUp(Now);
        shipment.PickUp(Now).Error.ShouldBe(ShipmentErrors.AlreadyPickedUp);

        shipment.Advance(1, Now);
        shipment.Advance(0.1, Now).Error.ShouldBe(ShipmentErrors.AlreadyDelivered);
    }
}

public sealed class AdvanceCouriersTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);

    private readonly ShippingDbContext _db = new(
        new DbContextOptionsBuilder<ShippingDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
        NullDomainEventDispatcher.Instance);

    private readonly FakeTimeProvider _clock = new(Start);
    private readonly AdvanceCouriersHandler _handler;

    public AdvanceCouriersTests() => _handler = new AdvanceCouriersHandler(
        _db,
        _clock,
        Options.Create(new CourierOptions { PickupDelay = TimeSpan.FromSeconds(10), StepsToDeliver = 4 }));

    public void Dispose() => _db.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<Shipment> Ship()
    {
        var shipment = Shipment.Create(Guid.NewGuid(), Guid.NewGuid(), new DeliveryAddress("1 Main St", "Cairo", "11511", "EG"),
            [new ShipmentItem(Guid.NewGuid(), "Keyboard", 1)], TrackingNumbers.New(Start), _clock.GetUtcNow()).Value;
        _db.Shipments.Add(shipment);
        await _db.SaveChangesAsync(Ct);
        return shipment;
    }

    private async Task<IReadOnlyList<CourierPosition>> Tick()
    {
        var result = await _handler.Handle(new AdvanceCouriers(), Ct);
        await _db.SaveChangesAsync(Ct);
        return result.Value;
    }

    [Fact]
    public async Task Parcels_wait_for_pickup_then_move_each_tick_until_delivered()
    {
        var shipment = await Ship();

        (await Tick()).ShouldBeEmpty();
        shipment.Status.ShouldBe(ShipmentStatus.Created);

        _clock.Advance(TimeSpan.FromSeconds(10));
        (await Tick()).ShouldHaveSingleItem().Progress.ShouldBe(0);
        shipment.Status.ShouldBe(ShipmentStatus.PickedUp);

        var progress = new List<double>();
        for (var i = 0; i < 4; i++)
        {
            var position = (await Tick()).ShouldHaveSingleItem();
            position.OrderId.ShouldBe(shipment.OrderId);
            progress.Add(position.Progress);
        }

        progress.ShouldBe([0.25, 0.5, 0.75, 1.0]);
        shipment.Status.ShouldBe(ShipmentStatus.Delivered);
        (await Tick()).ShouldBeEmpty(); // delivered parcels stop reporting
    }
}

public sealed class ShipmentStreamTests
{
    [Fact]
    public async Task Status_changes_are_appended_to_the_shipment_stream_keyed_by_order()
    {
        var outbox = new RecordingOutbox();
        var orderId = Guid.NewGuid();
        var shipmentId = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);

        await new StreamShipmentEvents(outbox).Handle(
            new ShipmentStatusChanged(shipmentId, orderId, "OMS261107ABCD2345", ShipmentStatus.InTransit, at),
            TestContext.Current.CancellationToken);

        var (message, key) = outbox.Streamed.ShouldHaveSingleItem();
        key.ShouldBe(orderId.ToString());
        message.ShouldBe(new ShipmentStream.ShipmentStatusChanged(orderId, shipmentId, "OMS261107ABCD2345", "InTransit", at));
    }
}
