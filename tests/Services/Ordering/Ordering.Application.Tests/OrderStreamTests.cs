using BuildingBlocks.Application.Messaging.Integration;
using Ordering.Application.Streaming;
using Ordering.Domain.Orders;
using DomainEvents = Ordering.Domain.Orders.Events;
using OrderStream = Contracts.Ordering;
using ShipmentStream = Contracts.Shipping;

namespace Ordering.Application.Tests;

public sealed class OrderStreamTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryOrderRepository _orders = new();
    private readonly RecordingOutbox _outbox = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Order PlacedOrder()
    {
        var order = Order.Place(
            CustomerId.New(),
            Address.Create("1 Main St", "Cairo", "11511", "EG").Value,
            [new OrderLineDraft(ProductId.New(), "Widget", Money.Create(10m, "USD").Value, Quantity.Create(2).Value)],
            Now).Value;
        _orders.Add(order);
        return order;
    }

    private Order ShippedOrder()
    {
        var order = PlacedOrder();
        order.MarkStockReserved(Now);
        order.MarkPaid(Now);
        order.MarkShipped(Now);
        order.ClearDomainEvents();
        return order;
    }

    [Fact]
    public async Task Placed_orders_are_appended_to_the_order_stream_keyed_by_order()
    {
        var order = PlacedOrder();

        await new StreamOrderEvents(_orders, _outbox).Handle(order.DomainEvents.OfType<DomainEvents.OrderPlaced>().Single(), Ct);

        var (message, kind, _) = _outbox.Messages.ShouldHaveSingleItem();
        kind.ShouldBe($"stream:{order.Id.Value}");
        message.ShouldBe(new OrderStream.OrderPlaced(order.Id.Value, order.CustomerId.Value, 20m, "USD", 2, Now));
    }

    [Fact]
    public async Task Status_changes_are_appended_with_the_customer_for_tracking()
    {
        var order = PlacedOrder();
        order.ClearDomainEvents();
        order.Cancel("changed my mind", Now.AddMinutes(1));

        await new StreamOrderEvents(_orders, _outbox).Handle(order.DomainEvents.OfType<DomainEvents.OrderStatusChanged>().Single(), Ct);

        _outbox.Messages.ShouldHaveSingleItem().Message.ShouldBe(
            new OrderStream.OrderStatusChanged(order.Id.Value, order.CustomerId.Value, "Cancelled", "changed my mind", Now.AddMinutes(1)));
    }

    private static ShipmentStream.ShipmentStatusChanged Shipment(Order order, string status, DateTimeOffset at) =>
        new(order.Id.Value, Guid.NewGuid(), "OMS261107AAAA2222", status, at);

    private static MessageContext Context => new(Guid.NewGuid(), null, null);

    [Fact]
    public async Task A_delivered_shipment_marks_the_order_delivered()
    {
        var order = ShippedOrder();
        var deliveredAt = Now.AddHours(2);

        await new MarkOrderDelivered(_orders).Handle(Shipment(order, "Delivered", deliveredAt), Context, Ct);

        order.Status.ShouldBe(OrderStatus.Delivered);
        order.UpdatedAt.ShouldBe(deliveredAt);
    }

    [Theory]
    [InlineData("Created")]
    [InlineData("PickedUp")]
    [InlineData("InTransit")]
    public async Task Other_shipment_statuses_do_not_change_the_order(string status)
    {
        var order = ShippedOrder();

        await new MarkOrderDelivered(_orders).Handle(Shipment(order, status, Now), Context, Ct);

        order.Status.ShouldBe(OrderStatus.Shipped);
    }

    [Fact]
    public async Task A_repeated_delivery_event_is_harmless()
    {
        var order = ShippedOrder();
        var handler = new MarkOrderDelivered(_orders);

        await handler.Handle(Shipment(order, "Delivered", Now), Context, Ct);
        order.ClearDomainEvents();
        await handler.Handle(Shipment(order, "Delivered", Now.AddMinutes(5)), Context, Ct);

        order.Status.ShouldBe(OrderStatus.Delivered);
        order.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task Delivery_before_the_saga_recorded_the_shipment_is_retried_later()
    {
        var order = PlacedOrder();

        // Thrown so the Kafka consumer retries in place until the saga's ShipmentCreated has been applied.
        await Should.ThrowAsync<InvalidOperationException>(
            () => new MarkOrderDelivered(_orders).Handle(Shipment(order, "Delivered", Now), Context, Ct));
    }

    [Fact]
    public async Task Deliveries_for_unknown_orders_are_ignored()
    {
        await new MarkOrderDelivered(_orders).Handle(
            new ShipmentStream.ShipmentStatusChanged(Guid.NewGuid(), Guid.NewGuid(), "OMS", "Delivered", Now), Context, Ct);
    }
}
