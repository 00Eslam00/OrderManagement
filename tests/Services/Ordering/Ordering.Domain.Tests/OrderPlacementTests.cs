using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using static Ordering.Domain.Tests.OrderMother;

namespace Ordering.Domain.Tests;

public sealed class OrderPlacementTests
{
    [Fact]
    public void Placing_an_order_starts_it_in_pending_with_its_lines()
    {
        var customerId = CustomerId.New();
        var line = Line(unitPrice: 2.50m, quantity: 4);

        var order = Order.Place(customerId, Address(), [line], PlacedAt).Value;

        order.Id.Value.ShouldNotBe(Guid.Empty);
        order.CustomerId.ShouldBe(customerId);
        order.ShippingAddress.ShouldBe(Address());
        order.Status.ShouldBe(OrderStatus.Pending);
        order.PlacedAt.ShouldBe(PlacedAt);
        order.UpdatedAt.ShouldBe(PlacedAt);
        order.Lines.Count.ShouldBe(1);
        order.Lines[0].ProductId.ShouldBe(line.ProductId);
        order.Lines[0].LineTotal.ShouldBe(Money.Create(10m, "USD").Value);
    }

    [Fact]
    public void Total_is_the_sum_of_line_totals()
    {
        var order = Pending(Line(unitPrice: 2.50m, quantity: 4), Line(unitPrice: 1.25m, quantity: 2));

        order.Total.ShouldBe(Money.Create(12.50m, "USD").Value);
    }

    [Fact]
    public void Placing_an_order_raises_order_placed_with_a_snapshot_for_projections()
    {
        var order = Pending(Line(unitPrice: 5m, quantity: 2), Line(unitPrice: 1m, quantity: 3));

        var placed = order.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<OrderPlaced>();
        placed.OrderId.ShouldBe(order.Id);
        placed.CustomerId.ShouldBe(order.CustomerId);
        placed.TotalAmount.ShouldBe(13m);
        placed.Currency.ShouldBe("USD");
        placed.ItemCount.ShouldBe(5);
        placed.PlacedAt.ShouldBe(PlacedAt);
    }

    [Fact]
    public void An_order_needs_at_least_one_line()
    {
        Order.Place(CustomerId.New(), Address(), [], PlacedAt).Error.ShouldBe(OrderErrors.NoLines);
    }

    [Fact]
    public void All_lines_must_share_one_currency()
    {
        var result = Order.Place(CustomerId.New(), Address(), [Line(currency: "USD"), Line(currency: "EUR")], PlacedAt);

        result.Error.ShouldBe(OrderErrors.MixedCurrencies);
    }

    [Fact]
    public void The_same_product_cannot_appear_on_two_lines()
    {
        var productId = ProductId.New();

        var result = Order.Place(CustomerId.New(), Address(), [Line(productId: productId), Line(productId: productId)], PlacedAt);

        result.Error.ShouldBe(OrderErrors.DuplicateProduct);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Every_line_needs_a_product_name(string name)
    {
        var line = Line() with { ProductName = name };

        Order.Place(CustomerId.New(), Address(), [line], PlacedAt).Error.ShouldBe(OrderErrors.ProductNameRequired);
    }
}
