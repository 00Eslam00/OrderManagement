using BuildingBlocks.Domain;
using Contracts.Inventory;
using Contracts.Payment;
using Contracts.Shipping;
using Ordering.Domain.Orders;

namespace Ordering.Application.Fulfillment;

public enum FulfillmentState
{
    AwaitingStock,
    AwaitingPayment,
    AwaitingShipment,
    Completed,
    Failed,
    Cancelled,
}

/// <summary>
/// Orchestrates one order across Inventory, Payment and Shipping (ADR-0011):
/// <c>ReserveStock → AuthorizePayment → CreateShipment → FulfillStock</c>, compensating with
/// <c>ReleaseStock</c> / <c>RefundPayment</c> on decline, cancellation or timeout.
/// <para>
/// It is a pure state machine: each step moves the <see cref="Order"/> aggregate and queues commands in
/// <see cref="TakeOutgoing"/>; the caller writes those to the outbox in the same transaction. Delivery is
/// at-least-once, so duplicate replies are ignored and late ones that arrive after failure or cancellation
/// are undone rather than applied.
/// </para>
/// </summary>
public sealed class OrderFulfillmentSaga
{
    private readonly List<object> _outgoing = [];

    private OrderFulfillmentSaga(Guid orderId, TimeSpan stepTimeout, DateTimeOffset now)
    {
        OrderId = orderId;
        StepTimeout = stepTimeout;
        StartedAt = now;
        State = FulfillmentState.AwaitingStock;
        Advance(now);
    }

    // For EF Core materialization.
    private OrderFulfillmentSaga()
    {
    }

    public Guid OrderId { get; private set; }

    public FulfillmentState State { get; private set; }

    /// <summary>How long each step may take before the saga gives up and compensates.</summary>
    public TimeSpan StepTimeout { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>When the current step times out; null once the saga has finished.</summary>
    public DateTimeOffset? DeadlineAt { get; private set; }

    public Guid? PaymentId { get; private set; }

    public string? TrackingNumber { get; private set; }

    public string? FailureReason { get; private set; }

    /// <summary>Optimistic-concurrency token: two replies for the same order can't both apply.</summary>
    public int Version { get; private set; }

    public bool IsFinished => State is FulfillmentState.Completed or FulfillmentState.Failed or FulfillmentState.Cancelled;

    public static OrderFulfillmentSaga Start(Order order, DateTimeOffset now, TimeSpan stepTimeout)
    {
        ArgumentNullException.ThrowIfNull(order);

        var saga = new OrderFulfillmentSaga(order.Id.Value, stepTimeout, now);
        saga._outgoing.Add(new ReserveStock(
            order.Id.Value,
            [.. order.Lines.Select(l => new StockLine(l.ProductId.Value, l.Quantity.Value))]));
        return saga;
    }

    /// <summary>Commands produced by the last steps, to be written to the outbox. Clears the list.</summary>
    public IReadOnlyList<object> TakeOutgoing()
    {
        var outgoing = _outgoing.ToList();
        _outgoing.Clear();
        return outgoing;
    }

    public void Handle(StockReserved message, Order order, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(order);

        switch (State)
        {
            case FulfillmentState.AwaitingStock:
                Apply(order.MarkStockReserved(now));
                State = FulfillmentState.AwaitingPayment;
                Advance(now);
                _outgoing.Add(new AuthorizePayment(OrderId, order.CustomerId.Value, order.Total.Amount, order.Total.Currency));
                break;
            case FulfillmentState.Failed or FulfillmentState.Cancelled:
                // The reservation landed after we gave up: give the stock back.
                _outgoing.Add(new ReleaseStock(OrderId));
                break;
        }
    }

    public void Handle(StockReservationFailed message, Order order, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(order);

        if (State == FulfillmentState.AwaitingStock)
        {
            Fail($"Out of stock: {message.Reason}", now);
            Apply(order.Fail(FailureReason!, now));
        }
    }

    public void Handle(PaymentAuthorized message, Order order, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(order);

        switch (State)
        {
            case FulfillmentState.AwaitingPayment:
                Apply(order.MarkPaid(now));
                PaymentId = message.PaymentId;
                State = FulfillmentState.AwaitingShipment;
                Advance(now);
                var address = order.ShippingAddress;
                _outgoing.Add(new CreateShipment(
                    OrderId,
                    order.CustomerId.Value,
                    new ShipmentAddress(address.Street, address.City, address.PostalCode, address.Country),
                    [.. order.Lines.Select(l => new ShipmentLine(l.ProductId.Value, l.ProductName, l.Quantity.Value))]));
                break;
            case FulfillmentState.Failed or FulfillmentState.Cancelled:
                // Charged after we gave up: give the money back.
                _outgoing.Add(new RefundPayment(OrderId));
                break;
        }
    }

    public void Handle(PaymentDeclined message, Order order, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(order);

        if (State == FulfillmentState.AwaitingPayment)
        {
            Fail($"Payment declined: {message.Reason}", now);
            Apply(order.Fail(FailureReason!, now));
            _outgoing.Add(new ReleaseStock(OrderId));
        }
    }

    public void Handle(ShipmentCreated message, Order order, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(order);

        if (State == FulfillmentState.AwaitingShipment)
        {
            Apply(order.MarkShipped(now));
            TrackingNumber = message.TrackingNumber;
            State = FulfillmentState.Completed;
            Finish(now);
            _outgoing.Add(new FulfillStock(OrderId));
        }
    }

    /// <summary>The customer cancelled the order (the order is already Cancelled): undo what has happened so far.</summary>
    public void OrderCancelled(DateTimeOffset now)
    {
        if (IsFinished)
        {
            return;
        }

        var paid = State == FulfillmentState.AwaitingShipment;
        State = FulfillmentState.Cancelled;
        Finish(now);
        Compensate(paid);
    }

    /// <summary>The current step missed its deadline: give up and compensate.</summary>
    public void TimeOut(Order order, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(order);

        if (IsFinished)
        {
            return;
        }

        var waitingFor = State switch
        {
            FulfillmentState.AwaitingStock => "stock reservation",
            FulfillmentState.AwaitingPayment => "payment",
            _ => "shipment",
        };
        var paid = State == FulfillmentState.AwaitingShipment;

        // State first: changing the order raises OrderStatusChanged, whose handler must see a finished saga.
        Fail($"Timed out waiting for {waitingFor}", now);
        Apply(paid ? order.Cancel(FailureReason!, now) : order.Fail(FailureReason!, now));
        Compensate(paid);
    }

    private void Compensate(bool paid)
    {
        // Release even while still awaiting stock: a reservation may be in flight. Release is idempotent.
        _outgoing.Add(new ReleaseStock(OrderId));
        if (paid)
        {
            _outgoing.Add(new RefundPayment(OrderId));
        }
    }

    private void Fail(string reason, DateTimeOffset now)
    {
        State = FulfillmentState.Failed;
        FailureReason = reason;
        Finish(now);
    }

    private void Advance(DateTimeOffset now)
    {
        DeadlineAt = now + StepTimeout;
        Touch(now);
    }

    private void Finish(DateTimeOffset now)
    {
        DeadlineAt = null;
        Touch(now);
    }

    private void Touch(DateTimeOffset now)
    {
        UpdatedAt = now;
        Version++;
    }

    /// <summary>The saga and the order change in one transaction, so a rejected order transition is a bug.</summary>
    private void Apply(Result orderTransition)
    {
        if (orderTransition.IsFailure)
        {
            throw new InvalidOperationException(
                $"Saga for order {OrderId} in state {State} could not update the order: {orderTransition.Error.Description}");
        }
    }
}
