using BuildingBlocks.Domain;

namespace Inventory.Domain.Stock;

public static class StockErrors
{
    public static readonly Error NegativeQuantity = Error.Validation("Stock.NegativeQuantity", "Stock on hand cannot be negative.");

    public static readonly Error QuantityNotPositive = Error.Validation("Stock.QuantityNotPositive", "Quantity must be greater than zero.");

    public static Error NotFound(ProductId productId) =>
        Error.NotFound("Stock.NotFound", $"No stock item exists for product '{productId}'.");

    public static Error AlreadyExists(ProductId productId) =>
        Error.Conflict("Stock.AlreadyExists", $"A stock item already exists for product '{productId}'.");

    public static Error Insufficient(ProductId productId, int requested, int available) =>
        Error.Conflict("Stock.Insufficient", $"Product '{productId}' has {available} available; {requested} requested.");

    public static Error ReservationMismatch(ProductId productId, OrderId orderId) =>
        Error.Conflict("Stock.ReservationMismatch", $"Order '{orderId}' already holds a different quantity of product '{productId}'.");

    public static Error ReservationNotFound(ProductId productId, OrderId orderId) =>
        Error.NotFound("Stock.ReservationNotFound", $"Order '{orderId}' has no reservation for product '{productId}'.");
}
