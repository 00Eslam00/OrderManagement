using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using BuildingBlocks.Web;
using Catalog.Api.Data;
using Catalog.Api.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;

namespace Catalog.Api.Features.Products;

public sealed record DeactivateProduct(Guid Id) : ICommand, IRetryOnConcurrencyConflict;

internal sealed class DeactivateProductHandler(CatalogDbContext db, HybridCache cache, TimeProvider clock) : ICommandHandler<DeactivateProduct>
{
    public async Task<Result> Handle(DeactivateProduct request, CancellationToken cancellationToken)
    {
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == request.Id, cancellationToken);
        if (product is null)
        {
            return ProductErrors.NotFound(request.Id);
        }

        product.Deactivate(clock.GetUtcNow());

        // Commit first, then evict (see UpdateProductHandler).
        await db.SaveChangesAsync(cancellationToken);
        await cache.RemoveAsync(ProductCache.Key(request.Id), cancellationToken);
        return Result.Success();
    }
}

internal static class DeactivateProductEndpoint
{
    public static void Map(RouteGroupBuilder products) =>
        products.MapDelete("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
                (await sender.Send(new DeactivateProduct(id), ct)).Match(Results.NoContent))
            .RequireAuthorization(AuthorizationPolicies.Admin)
            .WithName(nameof(DeactivateProduct))
            .WithSummary("Deactivate (soft-delete) a product")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
}
