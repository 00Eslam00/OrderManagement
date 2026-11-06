using Catalog.Api.Features.Products;

namespace Catalog.Tests;

public sealed class ValidatorTests
{
    [Fact]
    public void Create_requires_sku_name_and_currency()
    {
        var errors = new CreateProductValidator()
            .Validate(new CreateProduct("", "", null, -1m, ""))
            .Errors.Select(e => e.PropertyName).Distinct();

        errors.ShouldBe(["Sku", "Name", "Price", "Currency"], ignoreOrder: true);
    }

    [Fact]
    public void Create_limits_description_length()
    {
        new CreateProductValidator()
            .Validate(new CreateProduct("SKU-1", "Name", new string('x', 2001), 1m, "USD"))
            .Errors.ShouldContain(e => e.PropertyName == "Description");
    }

    [Theory]
    [InlineData(0, 20, "Page")]
    [InlineData(1, 0, "PageSize")]
    [InlineData(1, 101, "PageSize")]
    public void List_validates_paging(int page, int pageSize, string property)
    {
        new ListProductsValidator()
            .Validate(new ListProducts(null, false, page, pageSize))
            .Errors.ShouldContain(e => e.PropertyName == property);
    }
}
