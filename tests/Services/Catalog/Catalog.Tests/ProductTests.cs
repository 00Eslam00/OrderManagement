using BuildingBlocks.Domain;
using Catalog.Api.Domain;

namespace Catalog.Tests;

public sealed class ProductTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 7, 9, 0, 0, TimeSpan.Zero);

    private static Product Keyboard() => Product.Create("kb-001", "Mechanical Keyboard", "Brown switches", 49.99m, "usd", Now).Value;

    [Fact]
    public void Creates_an_active_product_with_normalized_sku_and_currency()
    {
        var product = Product.Create("  kb-001 ", " Mechanical Keyboard ", "Brown switches", 49.99m, "usd", Now).Value;

        product.Id.ShouldNotBe(Guid.Empty);
        product.Sku.ShouldBe("KB-001");
        product.Name.ShouldBe("Mechanical Keyboard");
        product.Price.ShouldBe(49.99m);
        product.Currency.ShouldBe("USD");
        product.IsActive.ShouldBeTrue();
        product.CreatedAt.ShouldBe(Now);
        product.UpdatedAt.ShouldBe(Now);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("-abc")]
    [InlineData("has space")]
    [InlineData("way-too-long-sku-value-over-32-chars")]
    public void Rejects_invalid_skus(string sku)
    {
        Product.Create(sku, "Name", null, 1m, "USD", Now).Error.ShouldBe(ProductErrors.InvalidSku);
    }

    [Theory]
    [InlineData("", 1, "USD", "Product.NameRequired")]
    [InlineData("Name", -1, "USD", "Product.NegativePrice")]
    [InlineData("Name", 1, "US", "Product.InvalidCurrency")]
    public void Rejects_invalid_details(string name, decimal price, string currency, string expectedCode)
    {
        var result = Product.Create("SKU-1", name, null, price, currency, Now);

        result.Error.Code.ShouldBe(expectedCode);
        result.Error.Type.ShouldBe(ErrorType.Validation);
    }

    [Fact]
    public void Updating_replaces_details_and_touches_updated_at()
    {
        var product = Keyboard();

        product.Update("Silent Keyboard", null, 59m, "EUR", Now.AddHours(1)).IsSuccess.ShouldBeTrue();

        (product.Name, product.Description, product.Price, product.Currency).ShouldBe(("Silent Keyboard", (string?)null, 59m, "EUR"));
        product.UpdatedAt.ShouldBe(Now.AddHours(1));
        product.Sku.ShouldBe("KB-001");
    }

    [Fact]
    public void Updating_with_invalid_details_changes_nothing()
    {
        var product = Keyboard();

        product.Update("", null, -5m, "EUR", Now.AddHours(1)).IsFailure.ShouldBeTrue();

        (product.Name, product.Price, product.UpdatedAt).ShouldBe(("Mechanical Keyboard", 49.99m, Now));
    }

    [Fact]
    public void Deactivating_is_idempotent()
    {
        var product = Keyboard();

        product.Deactivate(Now.AddHours(1));
        product.Deactivate(Now.AddHours(2));

        product.IsActive.ShouldBeFalse();
        product.UpdatedAt.ShouldBe(Now.AddHours(1));
    }
}
