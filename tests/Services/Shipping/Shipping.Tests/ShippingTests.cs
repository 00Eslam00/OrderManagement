using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Persistence;
using Contracts.Shipping;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Shipping.Api.Data;
using Shipping.Api.Domain;
using Shipping.Api.Messaging;

namespace Shipping.Tests;

internal sealed class RecordingOutbox : IMessageOutbox
{
    public List<object> Published { get; } = [];

    public List<(object Message, string Key)> Streamed { get; } = [];

    public void Publish<TEvent>(TEvent message, Guid? correlationId = null)
        where TEvent : class => Published.Add(message);

    public void Send<TCommand>(TCommand message, Guid? correlationId = null)
        where TCommand : class => throw new InvalidOperationException("Shipping only replies with events.");

    public void Stream<TEvent>(TEvent message, string partitionKey, Guid? correlationId = null)
        where TEvent : class => Streamed.Add((message, partitionKey));
}

public sealed class ShipmentTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly DeliveryAddress Address = new("1 Main St", "Cairo", "11511", "EG");

    [Fact]
    public void Creates_a_shipment_with_its_items_and_tracking_number()
    {
        var orderId = Guid.NewGuid();

        var shipment = Shipment.Create(orderId, Guid.NewGuid(), Address, [new ShipmentItem(Guid.NewGuid(), "Keyboard", 2)], "OMS261107ABCD2345", Now).Value;

        shipment.OrderId.ShouldBe(orderId);
        shipment.Status.ShouldBe(ShipmentStatus.Created);
        shipment.TrackingNumber.ShouldBe("OMS261107ABCD2345");
        shipment.Address.ShouldBe(Address);
        shipment.Items.ShouldHaveSingleItem().Quantity.ShouldBe(2);
    }

    [Fact]
    public void A_shipment_needs_at_least_one_item()
    {
        Shipment.Create(Guid.NewGuid(), Guid.NewGuid(), Address, [], "OMS261107ABCD2345", Now).Error.ShouldBe(ShipmentErrors.NoItems);
    }

    [Fact]
    public void Tracking_numbers_carry_the_date_and_a_random_suffix_without_ambiguous_characters()
    {
        var numbers = Enumerable.Range(0, 200).Select(_ => TrackingNumbers.New(Now)).ToList();

        numbers.ShouldAllBe(n => System.Text.RegularExpressions.Regex.IsMatch(n, "^OMS261107[A-HJ-NP-Z2-9]{8}$"));
        numbers.Distinct().Count().ShouldBe(200);
    }
}

public sealed class ShipmentMessageHandlerTests : IDisposable
{
    private readonly ShippingDbContext _db = new(
        new DbContextOptionsBuilder<ShippingDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
        NullDomainEventDispatcher.Instance);

    private readonly RecordingOutbox _outbox = new();
    private readonly ShipmentMessageHandler _handler;

    public ShipmentMessageHandlerTests() =>
        _handler = new ShipmentMessageHandler(_db, _outbox, new FakeTimeProvider(new DateTimeOffset(2026, 11, 7, 12, 0, 0, TimeSpan.Zero)));

    public void Dispose() => _db.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CreateShipment Command(Guid orderId) => new(
        orderId,
        Guid.NewGuid(),
        new ShipmentAddress("1 Main St", "Cairo", "11511", "EG"),
        [new ShipmentLine(Guid.NewGuid(), "Keyboard", 2)]);

    [Fact]
    public async Task Creates_the_shipment_and_reports_its_tracking_number()
    {
        var orderId = Guid.NewGuid();

        await _handler.Handle(Command(orderId), new MessageContext(Guid.NewGuid(), orderId, null), Ct);
        await _db.SaveChangesAsync(Ct);

        var shipment = await _db.Shipments.SingleAsync(s => s.OrderId == orderId, Ct);
        _outbox.Published.ShouldBe([new ShipmentCreated(orderId, shipment.Id, shipment.TrackingNumber)]);
    }

    [Fact]
    public async Task A_repeated_command_reports_the_existing_shipment()
    {
        var orderId = Guid.NewGuid();
        await _handler.Handle(Command(orderId), new MessageContext(Guid.NewGuid(), orderId, null), Ct);
        await _db.SaveChangesAsync(Ct);

        await _handler.Handle(Command(orderId), new MessageContext(Guid.NewGuid(), orderId, null), Ct);
        await _db.SaveChangesAsync(Ct);

        (await _db.Shipments.CountAsync(s => s.OrderId == orderId, Ct)).ShouldBe(1);
        _outbox.Published[1].ShouldBe(_outbox.Published[0]);
    }
}
