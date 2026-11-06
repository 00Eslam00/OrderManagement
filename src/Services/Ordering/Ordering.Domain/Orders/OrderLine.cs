using BuildingBlocks.Domain;

namespace Ordering.Domain.Orders;

/// <summary>What a caller asks for. Prices are a snapshot taken when the order is placed.</summary>
public sealed record OrderLineDraft(ProductId ProductId, string ProductName, Money UnitPrice, Quantity Quantity);

/// <summary>A line inside an <see cref="Order"/>. Only the aggregate creates or changes lines.</summary>
public sealed class OrderLine : Entity<Guid>
{
    internal OrderLine(ProductId productId, string productName, Money unitPrice, Quantity quantity)
        : base(Guid.CreateVersion7())
    {
        ProductId = productId;
        ProductName = productName;
        UnitPrice = unitPrice;
        Quantity = quantity;
    }

    // For EF Core materialization.
    private OrderLine()
        : base(Guid.Empty)
    {
        ProductName = null!;
        UnitPrice = null!;
        Quantity = null!;
    }

    public ProductId ProductId { get; private set; }

    public string ProductName { get; private set; }

    public Money UnitPrice { get; private set; }

    public Quantity Quantity { get; private set; }

    public Money LineTotal => UnitPrice.Multiply(Quantity.Value);
}
