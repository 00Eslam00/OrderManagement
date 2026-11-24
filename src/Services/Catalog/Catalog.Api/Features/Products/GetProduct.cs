using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using BuildingBlocks.Web;
using Catalog.Api.Data;
using Catalog.Api.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;

namespace Catalog.Api.Features.Products;

public sealed record GetProduct(Guid Id) : IQuery<ProductDto>;

/// <summary>Cache-aside through HybridCache: in-process L1, Redis L2, and one database call per key on a stampede.</summary>
internal sealed class GetProductHandler(CatalogDbContext db, HybridCache cache) : IQueryHandler<GetProduct, ProductDto>
{
    public async Task<Result<ProductDto>> Handle(GetProduct request, CancellationToken cancellationToken)
    {
        var key = ProductCache.Key(request.Id);

        var product = await cache.GetOrCreateAsync(
            key,
            async token => await db.Products
                .AsNoTracking()
                .Where(p => p.Id == request.Id)
                .Select(p => new ProductDto(p.Id, p.Sku, p.Name, p.Description, p.Price, p.Currency, p.IsActive, p.UpdatedAt))
                .FirstOrDefaultAsync(token),
            ProductCache.EntryOptions,
            cancellationToken: cancellationToken);

        if (product is null)
        {
            // Don't keep a cached "miss" around.
            await cache.RemoveAsync(key, cancellationToken);
            return ProductErrors.NotFound(request.Id);
        }

        return product;
    }
}

internal static class GetProductEndpoint
{
    public static void Map(RouteGroupBuilder products) =>
        products.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
                (await sender.Send(new GetProduct(id), ct)).Match(Results.Ok))
            .AllowAnonymous() // public browsing
            .WithName(nameof(GetProduct))
            .WithSummary("Get a product (cached)")
            .Produces<ProductDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);
}
