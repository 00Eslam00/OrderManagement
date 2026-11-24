using BuildingBlocks.Domain;

namespace Ordering.Domain.Orders;

public static class OrderErrors
{
    public static readonly Error NoLines = Error.Validation("Order.NoLines", "An order needs at least one line.");

    public static readonly Error MixedCurrencies = Error.Validation("Order.MixedCurrencies", "All lines must use the same currency.");

    public static readonly Error DuplicateProduct = Error.Validation("Order.DuplicateProduct", "A product can appear on only one line.");

    public static readonly Error ProductNameRequired = Error.Validation("Order.ProductNameRequired", "Every line needs a product name.");

    public static readonly Error ReasonRequired = Error.Validation("Order.ReasonRequired", "A reason is required.");

    public static readonly Error CustomerRequired = Error.Validation("Order.CustomerRequired", "Staff must give the customerId whose orders to list.");

    public static readonly Error OtherCustomersOrders = Error.Forbidden("Order.Forbidden", "You can only list your own orders.");

    public static Error NotFound(OrderId id) => Error.NotFound("Order.NotFound", $"Order '{id}' was not found.");

    public static Error InvalidTransition(OrderStatus from, OrderStatus to) =>
        Error.Conflict("Order.InvalidTransition", $"An order cannot move from {from} to {to}.");
}
