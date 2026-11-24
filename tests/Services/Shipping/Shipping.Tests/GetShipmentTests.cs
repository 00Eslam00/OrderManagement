using BuildingBlocks.Domain;
using BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore;
using Shipping.Api.Data;
using Shipping.Api.Domain;
using Shipping.Api.Features;
using TestSupport;

namespace Shipping.Tests;

public sealed class GetShipmentTests : IDisposable
{
    private readonly ShippingDbContext _db = new(
        new DbContextOptionsBuilder<ShippingDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
        NullDomainEventDispatcher.Instance);

    public void Dispose() => _db.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<Shipment> Stored(Guid customerId)
    {
        var shipment = Shipment.Create(Guid.NewGuid(), customerId, new DeliveryAddress("1 Main St", "Cairo", "11511", "EG"),
            [new ShipmentItem(Guid.NewGuid(), "Keyboard", 1)], "OMS261124ABCD2345", DateTimeOffset.UnixEpoch).Value;
        _db.Shipments.Add(shipment);
        await _db.SaveChangesAsync(Ct);
        return shipment;
    }

    [Fact]
    public async Task Customers_track_their_own_shipment()
    {
        var customerId = Guid.NewGuid();
        var shipment = await Stored(customerId);

        var result = await new GetShipmentHandler(_db, TestCurrentUser.Customer(customerId)).Handle(new GetShipment(shipment.OrderId), Ct);

        result.Value.TrackingNumber.ShouldBe("OMS261124ABCD2345");
    }

    [Fact]
    public async Task Another_customers_shipment_looks_missing()
    {
        var shipment = await Stored(Guid.NewGuid());

        var result = await new GetShipmentHandler(_db, TestCurrentUser.Customer(Guid.NewGuid())).Handle(new GetShipment(shipment.OrderId), Ct);

        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    [Fact]
    public async Task Staff_see_any_shipment()
    {
        var shipment = await Stored(Guid.NewGuid());

        (await new GetShipmentHandler(_db, TestCurrentUser.Admin()).Handle(new GetShipment(shipment.OrderId), Ct)).IsSuccess.ShouldBeTrue();
    }
}
