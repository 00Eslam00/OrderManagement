using BuildingBlocks.Application.Messaging.Integration;
using Contracts.Inventory;
using Contracts.Payment;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Ordering.Application.Fulfillment;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;

namespace Ordering.Application.Tests;

internal sealed class InMemorySagas : IFulfillmentSagaRepository
{
    public Dictionary<Guid, OrderFulfillmentSaga> Sagas { get; } = [];

    public Task<OrderFulfillmentSaga?> GetAsync(Guid orderId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Sagas.GetValueOrDefault(orderId));

    public Task<IReadOnlyList<OrderFulfillmentSaga>> GetPastDeadlineAsync(DateTimeOffset now, int max, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<OrderFulfillmentSaga>>([.. Sagas.Values.Where(s => s.DeadlineAt <= now).Take(max)]);

    public void Add(OrderFulfillmentSaga saga) => Sagas.Add(saga.OrderId, saga);
}

internal sealed class RecordingOutbox : IMessageOutbox
{
    public List<(object Message, string Kind, Guid? CorrelationId)> Messages { get; } = [];

    public void Publish<TEvent>(TEvent message, Guid? correlationId = null)
        where TEvent : class => Messages.Add((message, "event", correlationId));

    public void Send<TCommand>(TCommand message, Guid? correlationId = null)
        where TCommand : class => Messages.Add((message, "command", correlationId));

    public void Stream<TEvent>(TEvent message, string partitionKey, Guid? correlationId = null)
        where TEvent : class => Messages.Add((message, $"stream:{partitionKey}", correlationId));
}

public sealed class FulfillmentHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryOrderRepository _orders = new();
    private readonly InMemorySagas _sagas = new();
    private readonly RecordingOutbox _outbox = new();
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly IOptions<FulfillmentOptions> _options = Options.Create(new FulfillmentOptions { StepTimeout = TimeSpan.FromMinutes(2) });

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MessageContext Context(Guid orderId) => new(Guid.NewGuid(), orderId, null);

    private async Task<Order> PlacedOrderWithSaga()
    {
        var order = Order.Place(
            CustomerId.New(),
            Address.Create("1 Main St", "Cairo", "11511", "EG").Value,
            [new OrderLineDraft(ProductId.New(), "Widget", Money.Create(10m, "USD").Value, Quantity.Create(2).Value)],
            Now).Value;
        _orders.Add(order);

        var placed = order.DomainEvents.OfType<OrderPlaced>().Single();
        await new StartFulfillmentOnOrderPlaced(_orders, _sagas, _outbox, _clock, _options).Handle(placed, Ct);
        return order;
    }

    [Fact]
    public async Task Placing_an_order_starts_its_saga_and_requests_stock()
    {
        var order = await PlacedOrderWithSaga();

        _sagas.Sagas[order.Id.Value].State.ShouldBe(FulfillmentState.AwaitingStock);
        var (message, kind, correlationId) = _outbox.Messages.ShouldHaveSingleItem();
        message.ShouldBeOfType<ReserveStock>().OrderId.ShouldBe(order.Id.Value);
        kind.ShouldBe("command");
        correlationId.ShouldBe(order.Id.Value);
    }

    [Fact]
    public async Task Replies_advance_the_saga_and_send_the_next_command()
    {
        var order = await PlacedOrderWithSaga();
        _outbox.Messages.Clear();

        await new FulfillmentReplyHandler(_orders, _sagas, _outbox, _clock)
            .Handle(new StockReserved(order.Id.Value), Context(order.Id.Value), Ct);

        order.Status.ShouldBe(OrderStatus.StockReserved);
        _outbox.Messages.ShouldHaveSingleItem().Message.ShouldBeOfType<AuthorizePayment>();
    }

    [Fact]
    public async Task Replies_for_unknown_orders_are_ignored()
    {
        await new FulfillmentReplyHandler(_orders, _sagas, _outbox, _clock)
            .Handle(new PaymentAuthorized(Guid.NewGuid(), Guid.NewGuid()), Context(Guid.NewGuid()), Ct);

        _outbox.Messages.ShouldBeEmpty();
    }

    [Fact]
    public async Task Customer_cancellation_compensates_through_the_saga()
    {
        var order = await PlacedOrderWithSaga();
        _outbox.Messages.Clear();
        order.Cancel("changed my mind", Now);
        var cancelled = order.DomainEvents.OfType<OrderStatusChanged>().Single();

        await new CompensateCancelledOrder(_sagas, _outbox, _clock).Handle(cancelled, Ct);

        _sagas.Sagas[order.Id.Value].State.ShouldBe(FulfillmentState.Cancelled);
        _outbox.Messages.ShouldHaveSingleItem().Message.ShouldBe(new ReleaseStock(order.Id.Value));
    }

    [Fact]
    public async Task Other_status_changes_do_not_touch_the_saga()
    {
        var order = await PlacedOrderWithSaga();
        _outbox.Messages.Clear();
        var reserved = new OrderStatusChanged(order.Id, OrderStatus.Pending, OrderStatus.StockReserved, null, Now);

        await new CompensateCancelledOrder(_sagas, _outbox, _clock).Handle(reserved, Ct);

        _sagas.Sagas[order.Id.Value].State.ShouldBe(FulfillmentState.AwaitingStock);
        _outbox.Messages.ShouldBeEmpty();
    }

    [Fact]
    public async Task Stalled_sagas_time_out_once_their_deadline_passes()
    {
        var order = await PlacedOrderWithSaga();
        _outbox.Messages.Clear();
        var handler = new TimeOutStalledFulfillmentsHandler(_orders, _sagas, _outbox, _clock);

        (await handler.Handle(new TimeOutStalledFulfillments(), Ct)).Value.ShouldBe(0);

        _clock.Advance(TimeSpan.FromMinutes(2));
        (await handler.Handle(new TimeOutStalledFulfillments(), Ct)).Value.ShouldBe(1);
        order.Status.ShouldBe(OrderStatus.Failed);
        _outbox.Messages.ShouldHaveSingleItem().Message.ShouldBeOfType<ReleaseStock>();
    }
}
