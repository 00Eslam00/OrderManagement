using Contracts.Inventory;
using Contracts.Payment;
using Contracts.Shipping;
using Ordering.Application.Fulfillment;
using Ordering.Domain.Orders;

namespace Ordering.Application.Tests;

public sealed class OrderFulfillmentSagaTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan StepTimeout = TimeSpan.FromMinutes(2);

    private static Order NewOrder() => Order.Place(
        CustomerId.New(),
        Address.Create("1 Main St", "Cairo", "11511", "EG").Value,
        [
            new OrderLineDraft(ProductId.New(), "Keyboard", Money.Create(49.99m, "USD").Value, Quantity.Create(2).Value),
            new OrderLineDraft(ProductId.New(), "Mouse", Money.Create(10m, "USD").Value, Quantity.Create(1).Value),
        ],
        Now).Value;

    /// <summary>Drives a fresh saga and order to <paramref name="state"/> along a valid path, with no pending commands.</summary>
    private static (OrderFulfillmentSaga Saga, Order Order) In(FulfillmentState state)
    {
        var order = NewOrder();
        var saga = OrderFulfillmentSaga.Start(order, Now, StepTimeout);
        var id = order.Id.Value;

        switch (state)
        {
            case FulfillmentState.AwaitingStock:
                break;
            case FulfillmentState.AwaitingPayment:
                saga.Handle(new StockReserved(id), order, Now);
                break;
            case FulfillmentState.AwaitingShipment:
                saga.Handle(new StockReserved(id), order, Now);
                saga.Handle(new PaymentAuthorized(id, Guid.NewGuid()), order, Now);
                break;
            case FulfillmentState.Completed:
                saga.Handle(new StockReserved(id), order, Now);
                saga.Handle(new PaymentAuthorized(id, Guid.NewGuid()), order, Now);
                saga.Handle(new ShipmentCreated(id, Guid.NewGuid(), "TRK-1"), order, Now);
                break;
            case FulfillmentState.Failed:
                saga.Handle(new StockReservationFailed(id, "Stock.Insufficient", "none left"), order, Now);
                break;
            case FulfillmentState.Cancelled:
                order.Cancel("customer changed mind", Now);
                saga.OrderCancelled(Now);
                break;
        }

        saga.State.ShouldBe(state);
        saga.TakeOutgoing();
        return (saga, order);
    }

    private static Type[] Sent(OrderFulfillmentSaga saga) => [.. saga.TakeOutgoing().Select(m => m.GetType())];

    [Fact]
    public void Starting_asks_inventory_to_reserve_every_line()
    {
        var order = NewOrder();

        var saga = OrderFulfillmentSaga.Start(order, Now, StepTimeout);

        saga.OrderId.ShouldBe(order.Id.Value);
        saga.State.ShouldBe(FulfillmentState.AwaitingStock);
        saga.DeadlineAt.ShouldBe(Now + StepTimeout);
        var reserve = saga.TakeOutgoing().ShouldHaveSingleItem().ShouldBeOfType<ReserveStock>();
        reserve.OrderId.ShouldBe(order.Id.Value);
        reserve.Lines.ShouldBe(order.Lines.Select(l => new StockLine(l.ProductId.Value, l.Quantity.Value)));
    }

    [Fact]
    public void Happy_path_reserves_charges_ships_and_fulfills()
    {
        var (saga, order) = In(FulfillmentState.AwaitingStock);
        var id = order.Id.Value;
        var later = Now.AddMinutes(1);

        saga.Handle(new StockReserved(id), order, later);
        order.Status.ShouldBe(OrderStatus.StockReserved);
        saga.State.ShouldBe(FulfillmentState.AwaitingPayment);
        saga.DeadlineAt.ShouldBe(later + StepTimeout);
        var authorize = saga.TakeOutgoing().ShouldHaveSingleItem().ShouldBeOfType<AuthorizePayment>();
        authorize.ShouldBe(new AuthorizePayment(id, order.CustomerId.Value, 109.98m, "USD"));

        var paymentId = Guid.NewGuid();
        saga.Handle(new PaymentAuthorized(id, paymentId), order, later);
        order.Status.ShouldBe(OrderStatus.Paid);
        saga.State.ShouldBe(FulfillmentState.AwaitingShipment);
        saga.PaymentId.ShouldBe(paymentId);
        var ship = saga.TakeOutgoing().ShouldHaveSingleItem().ShouldBeOfType<CreateShipment>();
        ship.Address.ShouldBe(new ShipmentAddress("1 Main St", "Cairo", "11511", "EG"));
        ship.Lines.Select(l => (l.ProductName, l.Quantity)).ShouldBe([("Keyboard", 2), ("Mouse", 1)]);

        saga.Handle(new ShipmentCreated(id, Guid.NewGuid(), "TRK-42"), order, later);
        order.Status.ShouldBe(OrderStatus.Shipped);
        saga.State.ShouldBe(FulfillmentState.Completed);
        saga.TrackingNumber.ShouldBe("TRK-42");
        saga.DeadlineAt.ShouldBeNull();
        saga.TakeOutgoing().ShouldHaveSingleItem().ShouldBe(new FulfillStock(id));
    }

    [Fact]
    public void Out_of_stock_fails_the_order_with_nothing_to_compensate()
    {
        var (saga, order) = In(FulfillmentState.AwaitingStock);

        saga.Handle(new StockReservationFailed(order.Id.Value, "Stock.Insufficient", "only 1 left"), order, Now);

        saga.State.ShouldBe(FulfillmentState.Failed);
        saga.FailureReason.ShouldBe("Out of stock: only 1 left");
        order.Status.ShouldBe(OrderStatus.Failed);
        order.StatusReason.ShouldBe("Out of stock: only 1 left");
        Sent(saga).ShouldBeEmpty();
    }

    [Fact]
    public void Declined_payment_fails_the_order_and_releases_the_stock()
    {
        var (saga, order) = In(FulfillmentState.AwaitingPayment);

        saga.Handle(new PaymentDeclined(order.Id.Value, "insufficient funds"), order, Now);

        saga.State.ShouldBe(FulfillmentState.Failed);
        order.Status.ShouldBe(OrderStatus.Failed);
        order.StatusReason.ShouldBe("Payment declined: insufficient funds");
        saga.TakeOutgoing().ShouldBe([new ReleaseStock(order.Id.Value)]);
    }

    public static TheoryData<FulfillmentState, Type[]> CancellationCompensations() => new()
    {
        { FulfillmentState.AwaitingStock, [typeof(ReleaseStock)] },
        { FulfillmentState.AwaitingPayment, [typeof(ReleaseStock)] },
        { FulfillmentState.AwaitingShipment, [typeof(ReleaseStock), typeof(RefundPayment)] },
    };

    [Theory]
    [MemberData(nameof(CancellationCompensations))]
    public void Customer_cancellation_undoes_whatever_has_happened_so_far(FulfillmentState state, Type[] compensations)
    {
        var (saga, order) = In(state);
        order.Cancel("changed my mind", Now);

        saga.OrderCancelled(Now);

        saga.State.ShouldBe(FulfillmentState.Cancelled);
        saga.DeadlineAt.ShouldBeNull();
        Sent(saga).ShouldBe(compensations);
    }

    public static TheoryData<FulfillmentState, OrderStatus, Type[]> TimeoutCompensations() => new()
    {
        { FulfillmentState.AwaitingStock, OrderStatus.Failed, [typeof(ReleaseStock)] },
        { FulfillmentState.AwaitingPayment, OrderStatus.Failed, [typeof(ReleaseStock)] },
        { FulfillmentState.AwaitingShipment, OrderStatus.Cancelled, [typeof(ReleaseStock), typeof(RefundPayment)] },
    };

    [Theory]
    [MemberData(nameof(TimeoutCompensations))]
    public void A_step_that_never_answers_times_out_and_compensates(FulfillmentState state, OrderStatus orderStatus, Type[] compensations)
    {
        var (saga, order) = In(state);

        saga.TimeOut(order, Now.AddHours(1));

        saga.State.ShouldBe(FulfillmentState.Failed);
        saga.FailureReason!.ShouldStartWith("Timed out");
        order.Status.ShouldBe(orderStatus);
        Sent(saga).ShouldBe(compensations);
    }

    [Theory]
    [InlineData(FulfillmentState.Completed)]
    [InlineData(FulfillmentState.Failed)]
    [InlineData(FulfillmentState.Cancelled)]
    public void Finished_sagas_ignore_cancellation_and_timeouts(FulfillmentState state)
    {
        var (saga, order) = In(state);

        saga.OrderCancelled(Now);
        saga.TimeOut(order, Now.AddHours(1));

        saga.State.ShouldBe(state);
        Sent(saga).ShouldBeEmpty();
    }

    /// <summary>
    /// At-least-once delivery means replies arrive late, twice, or after the saga moved on. Duplicates are ignored;
    /// a reservation or payment that lands after the order failed or was cancelled is undone.
    /// </summary>
    public static TheoryData<FulfillmentState, string, Type[]> LateOrDuplicateMessages() => new()
    {
        { FulfillmentState.AwaitingPayment, nameof(StockReserved), [] },
        { FulfillmentState.AwaitingShipment, nameof(StockReserved), [] },
        { FulfillmentState.Completed, nameof(StockReserved), [] },
        { FulfillmentState.Failed, nameof(StockReserved), [typeof(ReleaseStock)] },
        { FulfillmentState.Cancelled, nameof(StockReserved), [typeof(ReleaseStock)] },
        { FulfillmentState.AwaitingShipment, nameof(PaymentAuthorized), [] },
        { FulfillmentState.Completed, nameof(PaymentAuthorized), [] },
        { FulfillmentState.Failed, nameof(PaymentAuthorized), [typeof(RefundPayment)] },
        { FulfillmentState.Cancelled, nameof(PaymentAuthorized), [typeof(RefundPayment)] },
        { FulfillmentState.AwaitingStock, nameof(PaymentAuthorized), [] },
        { FulfillmentState.AwaitingPayment, nameof(StockReservationFailed), [] },
        { FulfillmentState.Cancelled, nameof(StockReservationFailed), [] },
        { FulfillmentState.AwaitingShipment, nameof(PaymentDeclined), [] },
        { FulfillmentState.Cancelled, nameof(PaymentDeclined), [] },
        { FulfillmentState.Completed, nameof(ShipmentCreated), [] },
        { FulfillmentState.Cancelled, nameof(ShipmentCreated), [] },
    };

    [Theory]
    [MemberData(nameof(LateOrDuplicateMessages))]
    public void Late_or_duplicate_messages_never_move_the_saga_backwards(FulfillmentState state, string message, Type[] expected)
    {
        var (saga, order) = In(state);
        var statusBefore = order.Status;
        var id = order.Id.Value;

        switch (message)
        {
            case nameof(StockReserved): saga.Handle(new StockReserved(id), order, Now); break;
            case nameof(StockReservationFailed): saga.Handle(new StockReservationFailed(id, "x", "y"), order, Now); break;
            case nameof(PaymentAuthorized): saga.Handle(new PaymentAuthorized(id, Guid.NewGuid()), order, Now); break;
            case nameof(PaymentDeclined): saga.Handle(new PaymentDeclined(id, "x"), order, Now); break;
            case nameof(ShipmentCreated): saga.Handle(new ShipmentCreated(id, Guid.NewGuid(), "TRK"), order, Now); break;
        }

        saga.State.ShouldBe(state);
        order.Status.ShouldBe(statusBefore);
        Sent(saga).ShouldBe(expected);
    }

    [Fact]
    public void Each_step_changes_the_version_for_optimistic_concurrency()
    {
        var (saga, order) = In(FulfillmentState.AwaitingStock);
        var before = saga.Version;

        saga.Handle(new StockReserved(order.Id.Value), order, Now);

        saga.Version.ShouldBeGreaterThan(before);
    }
}
