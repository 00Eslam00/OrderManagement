using Ordering.Domain.Orders;

namespace Ordering.Domain.Tests;

/// <summary>Builds valid orders and lines for tests. Tests override only what they care about.</summary>
internal static class OrderMother
{
    public static readonly DateTimeOffset PlacedAt = new(2026, 11, 7, 10, 0, 0, TimeSpan.Zero);

    public static Address Address() => Orders.Address.Create("1 Main St", "Cairo", "11511", "EG").Value;

    public static OrderLineDraft Line(decimal unitPrice = 10m, int quantity = 1, string currency = "USD", ProductId? productId = null) =>
        new(
            productId ?? ProductId.New(),
            "Widget",
            Money.Create(unitPrice, currency).Value,
            Quantity.Create(quantity).Value);

    public static Order Pending(params OrderLineDraft[] lines) =>
        Order.Place(CustomerId.New(), Address(), lines.Length == 0 ? [Line()] : lines, PlacedAt).Value;

    /// <summary>Moves a new order to <paramref name="status"/> along the only valid path.</summary>
    public static Order InStatus(OrderStatus status)
    {
        var order = Pending();
        var at = PlacedAt.AddMinutes(1);

        switch (status)
        {
            case OrderStatus.Pending:
                break;
            case OrderStatus.StockReserved:
                order.MarkStockReserved(at);
                break;
            case OrderStatus.Paid:
                order.MarkStockReserved(at);
                order.MarkPaid(at);
                break;
            case OrderStatus.Shipped:
                order.MarkStockReserved(at);
                order.MarkPaid(at);
                order.MarkShipped(at);
                break;
            case OrderStatus.Delivered:
                order.MarkStockReserved(at);
                order.MarkPaid(at);
                order.MarkShipped(at);
                order.MarkDelivered(at);
                break;
            case OrderStatus.Cancelled:
                order.Cancel("changed my mind", at);
                break;
            case OrderStatus.Failed:
                order.Fail("payment declined", at);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(status));
        }

        order.Status.ShouldBe(status);
        order.ClearDomainEvents();
        return order;
    }
}
