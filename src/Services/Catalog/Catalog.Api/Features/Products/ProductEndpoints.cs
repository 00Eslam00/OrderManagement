namespace Catalog.Api.Features.Products;

internal static class ProductEndpoints
{
    public const string Route = "/api/v1/products";

    public static IEndpointRouteBuilder MapProductEndpoints(this IEndpointRouteBuilder app)
    {
        var products = app.MapGroup(Route).WithTags("Products");

        CreateProductEndpoint.Map(products);
        GetProductEndpoint.Map(products);
        ListProductsEndpoint.Map(products);
        UpdateProductEndpoint.Map(products);
        DeactivateProductEndpoint.Map(products);

        return app;
    }
}
