using BuildingBlocks.Domain;
using Ordering.Domain.Orders.Events;

namespace Ordering.Domain.Orders;

public enum OrderStatus
{
    Pending,
    StockReserved,
    Paid,
    Shipped,
    Delivered,
    Cancelled,
    Failed,
}

public sealed class Order : AggregateRoot<OrderId>
{
    /// <summary>The state machine. Anything not listed is rejected.</summary>
    private static readonly Dictionary<OrderStatus, OrderStatus[]> AllowedTransitions = new()
    {
        [OrderStatus.Pending] = [OrderStatus.StockReserved, OrderStatus.Cancelled, OrderStatus.Failed],
        [OrderStatus.StockReserved] = [OrderStatus.Paid, OrderStatus.Cancelled, OrderStatus.Failed],
        [OrderStatus.Paid] = [OrderStatus.Shipped, OrderStatus.Cancelled],
        [OrderStatus.Shipped] = [OrderStatus.Delivered],
        [OrderStatus.Delivered] = [],
        [OrderStatus.Cancelled] = [],
        [OrderStatus.Failed] = [],
    };

    private readonly List<OrderLine> _lines = [];

    private Order(OrderId id, CustomerId customerId, Address shippingAddress, DateTimeOffset placedAt)
        : base(id)
    {
        CustomerId = customerId;
        ShippingAddress = shippingAddress;
        Status = OrderStatus.Pending;
        PlacedAt = placedAt;
        UpdatedAt = placedAt;
    }

    // For EF Core materialization.
    private Order()
        : base(default) => ShippingAddress = null!;

    public CustomerId CustomerId { get; private set; }

    public Address ShippingAddress { get; private set; }

    public OrderStatus Status { get; private set; }

    /// <summary>Why the order was cancelled or failed.</summary>
    public string? StatusReason { get; private set; }

    public DateTimeOffset PlacedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyList<OrderLine> Lines => _lines.AsReadOnly();

    public Money Total => _lines.Select(l => l.LineTotal).Aggregate((sum, next) => sum.Add(next));

    public static Result<Order> Place(
        CustomerId customerId,
        Address shippingAddress,
        IReadOnlyCollection<OrderLineDraft> lines,
        DateTimeOffset placedAt)
    {
        ArgumentNullException.ThrowIfNull(lines);

        if (lines.Count == 0)
        {
            return OrderErrors.NoLines;
        }

        if (lines.Any(l => string.IsNullOrWhiteSpace(l.ProductName)))
        {
            return OrderErrors.ProductNameRequired;
        }

        if (lines.Select(l => l.UnitPrice.Currency).Distinct().Count() > 1)
        {
            return OrderErrors.MixedCurrencies;
        }

        if (lines.Select(l => l.ProductId).Distinct().Count() != lines.Count)
        {
            return OrderErrors.DuplicateProduct;
        }

        var order = new Order(OrderId.New(), customerId, shippingAddress, placedAt);
        order._lines.AddRange(lines.Select(l => new OrderLine(l.ProductId, l.ProductName.Trim(), l.UnitPrice, l.Quantity)));

        order.Raise(new OrderPlaced(
            order.Id,
            customerId,
            order.Total.Amount,
            order.Total.Currency,
            order._lines.Sum(l => l.Quantity.Value),
            placedAt));

        return order;
    }

    public Result MarkStockReserved(DateTimeOffset at) => TransitionTo(OrderStatus.StockReserved, null, at);

    public Result MarkPaid(DateTimeOffset at) => TransitionTo(OrderStatus.Paid, null, at);

    public Result MarkShipped(DateTimeOffset at) => TransitionTo(OrderStatus.Shipped, null, at);

    public Result MarkDelivered(DateTimeOffset at) => TransitionTo(OrderStatus.Delivered, null, at);

    public Result Cancel(string reason, DateTimeOffset at) => TransitionWithReason(OrderStatus.Cancelled, reason, at);

    public Result Fail(string reason, DateTimeOffset at) => TransitionWithReason(OrderStatus.Failed, reason, at);

    private Result TransitionWithReason(OrderStatus to, string reason, DateTimeOffset at) =>
        string.IsNullOrWhiteSpace(reason)
            ? OrderErrors.ReasonRequired
            : TransitionTo(to, reason.Trim(), at);

    private Result TransitionTo(OrderStatus to, string? reason, DateTimeOffset at)
    {
        if (!AllowedTransitions[Status].Contains(to))
        {
            return OrderErrors.InvalidTransition(Status, to);
        }

        var from = Status;
        Status = to;
        StatusReason = reason;
        UpdatedAt = at;
        Raise(new OrderStatusChanged(Id, from, to, reason, at));
        return Result.Success();
    }
}
