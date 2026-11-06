using BuildingBlocks.Domain;
using Microsoft.Extensions.Time.Testing;
using Ordering.Application.Orders.Commands;
using Ordering.Domain.Orders;

namespace Ordering.Application.Tests;

public sealed class CancelOrderTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryOrderRepository _orders = new();
    private readonly CancelOrderHandler _handler;

    public CancelOrderTests() => _handler = new CancelOrderHandler(_orders, new FakeTimeProvider(Now));

    private Order AddPendingOrder()
    {
        var line = new OrderLineDraft(ProductId.New(), "Widget", Money.Create(5m, "USD").Value, Quantity.Create(1).Value);
        var order = Order.Place(CustomerId.New(), Address.Create("1 Main St", "Cairo", "11511", "EG").Value, [line], Now.AddHours(-1)).Value;
        _orders.Add(order);
        return order;
    }

    [Fact]
    public async Task Cancels_a_pending_order()
    {
        var order = AddPendingOrder();

        var result = await _handler.Handle(new CancelOrder(order.Id.Value, "changed my mind"), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        order.Status.ShouldBe(OrderStatus.Cancelled);
        order.StatusReason.ShouldBe("changed my mind");
        order.UpdatedAt.ShouldBe(Now);
    }

    [Fact]
    public async Task Unknown_order_is_not_found()
    {
        var id = Guid.NewGuid();

        var result = await _handler.Handle(new CancelOrder(id, "x"), TestContext.Current.CancellationToken);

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

        var result = await _handler.Handle(new CancelOrder(order.Id.Value, "too late"), TestContext.Current.CancellationToken);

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
