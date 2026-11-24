using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Domain;
using Microsoft.Extensions.Time.Testing;
using Ordering.Application.Orders.Commands;
using Ordering.Domain.Orders;
using TestSupport;

namespace Ordering.Application.Tests;

public sealed class CancelOrderTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryOrderRepository _orders = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private CancelOrderHandler Handler(ICurrentUser user) => new(_orders, new FakeTimeProvider(Now), user);

    private Order AddPendingOrder()
    {
        var line = new OrderLineDraft(ProductId.New(), "Widget", Money.Create(5m, "USD").Value, Quantity.Create(1).Value);
        var order = Order.Place(CustomerId.New(), Address.Create("1 Main St", "Cairo", "11511", "EG").Value, [line], Now.AddHours(-1)).Value;
        _orders.Add(order);
        return order;
    }

    [Fact]
    public async Task Customers_cancel_their_own_pending_order()
    {
        var order = AddPendingOrder();

        var result = await Handler(TestCurrentUser.Customer(order.CustomerId.Value)).Handle(new CancelOrder(order.Id.Value, "changed my mind"), Ct);

        result.IsSuccess.ShouldBeTrue();
        order.Status.ShouldBe(OrderStatus.Cancelled);
        order.StatusReason.ShouldBe("changed my mind");
        order.UpdatedAt.ShouldBe(Now);
    }

    [Fact]
    public async Task Another_customers_order_cannot_be_cancelled_and_looks_missing()
    {
        var order = AddPendingOrder();

        var result = await Handler(TestCurrentUser.Customer(Guid.NewGuid())).Handle(new CancelOrder(order.Id.Value, "mischief"), Ct);

        result.Error.ShouldBe(OrderErrors.NotFound(order.Id));
        order.Status.ShouldBe(OrderStatus.Pending);
    }

    [Fact]
    public async Task Support_can_cancel_on_a_customers_behalf()
    {
        var order = AddPendingOrder();

        var result = await Handler(TestCurrentUser.Support()).Handle(new CancelOrder(order.Id.Value, "customer called support"), Ct);

        result.IsSuccess.ShouldBeTrue();
        order.Status.ShouldBe(OrderStatus.Cancelled);
    }

    [Fact]
    public async Task Unknown_order_is_not_found()
    {
        var id = Guid.NewGuid();

        var result = await Handler(TestCurrentUser.Support()).Handle(new CancelOrder(id, "x"), Ct);

        result.Error.ShouldBe(OrderErrors.NotFound(new OrderId(id)));
        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    [Fact]
    public async Task Cannot_cancel_a_shipped_order()
    {
        var order = AddPendingOrder();
        order.MarkStockReserved(Now);
        order.MarkPaid(Now);
        order.MarkShipped(Now);

        var result = await Handler(TestCurrentUser.Customer(order.CustomerId.Value)).Handle(new CancelOrder(order.Id.Value, "too late"), Ct);

        result.Error.ShouldBe(OrderErrors.InvalidTransition(OrderStatus.Shipped, OrderStatus.Cancelled));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void Validator_requires_a_reason(string? reason)
    {
        new CancelOrderValidator().Validate(new CancelOrder(Guid.NewGuid(), reason!))
            .Errors.ShouldContain(e => e.PropertyName == "Reason");
    }
}
