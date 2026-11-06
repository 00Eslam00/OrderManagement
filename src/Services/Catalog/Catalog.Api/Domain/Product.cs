using System.Text.RegularExpressions;
using BuildingBlocks.Domain;

namespace Catalog.Api.Domain;

public static partial class ProductErrors
{
    public static readonly Error InvalidSku = Error.Validation(
        "Product.InvalidSku", "SKU must be 3-32 characters of letters, digits or '-', starting with a letter or digit.");

    public static readonly Error NameRequired = Error.Validation("Product.NameRequired", "Name is required.");

    public static readonly Error NegativePrice = Error.Validation("Product.NegativePrice", "Price cannot be negative.");

    public static readonly Error InvalidCurrency = Error.Validation("Product.InvalidCurrency", "Currency must be a three-letter ISO 4217 code.");

    public static Error NotFound(Guid id) => Error.NotFound("Product.NotFound", $"Product '{id}' was not found.");

    public static Error DuplicateSku(string sku) => Error.Conflict("Product.DuplicateSku", $"A product with SKU '{sku}' already exists.");
}

/// <summary>
/// A sellable product. Catalog is a simple CRUD context, so this is a small entity with validation rather than
/// a rich aggregate; orders take a price snapshot, so price changes never rewrite past orders.
/// </summary>
public sealed partial class Product : AggregateRoot<Guid>
{
    private Product(Guid id, string sku, DateTimeOffset now)
        : base(id)
    {
        Sku = sku;
        CreatedAt = now;
        IsActive = true;
    }

    // For EF Core materialization.
    private Product()
        : base(Guid.Empty)
    {
    }

    public string Sku { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public decimal Price { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public bool IsActive { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static Result<Product> Create(string sku, string name, string? description, decimal price, string currency, DateTimeOffset now)
    {
        var normalizedSku = (sku ?? string.Empty).Trim().ToUpperInvariant();
        if (!SkuPattern().IsMatch(normalizedSku))
        {
            return ProductErrors.InvalidSku;
        }

        var product = new Product(Guid.CreateVersion7(), normalizedSku, now);
        var details = product.Update(name, description, price, currency, now);
        return details.IsSuccess ? product : details.Error;
    }

    public Result Update(string name, string? description, decimal price, string currency, DateTimeOffset now)
    {
        var trimmedName = name?.Trim() ?? string.Empty;
        var code = (currency ?? string.Empty).Trim().ToUpperInvariant();

        if (trimmedName.Length == 0)
        {
            return ProductErrors.NameRequired;
        }

        if (price < 0)
        {
            return ProductErrors.NegativePrice;
        }

        if (code.Length != 3 || !code.All(char.IsAsciiLetterUpper))
        {
            return ProductErrors.InvalidCurrency;
        }

        Name = trimmedName;
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        Price = price;
        Currency = code;
        UpdatedAt = now;
        return Result.Success();
    }

    /// <summary>Soft delete: past orders and links keep resolving. Idempotent.</summary>
    public void Deactivate(DateTimeOffset now)
    {
        if (!IsActive)
        {
            return;
        }

        IsActive = false;
        UpdatedAt = now;
    }

    [GeneratedRegex("^[A-Z0-9][A-Z0-9-]{2,31}$")]
    private static partial Regex SkuPattern();
}
