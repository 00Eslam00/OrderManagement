using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using BuildingBlocks.Web;
using Catalog.Api.Data;
using Catalog.Api.Domain;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;

namespace Catalog.Api.Features.Products;

public sealed record UpdateProduct(Guid Id, string Name, string? Description, decimal Price, string Currency)
    : ICommand, IRetryOnConcurrencyConflict;

internal sealed class UpdateProductValidator : AbstractValidator<UpdateProduct>
{
    public UpdateProductValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Description).MaximumLength(2000);
        RuleFor(x => x.Price).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Currency).NotEmpty().Length(3);
    }
}

internal sealed class UpdateProductHandler(CatalogDbContext db, HybridCache cache, TimeProvider clock) : ICommandHandler<UpdateProduct>
{
    public async Task<Result> Handle(UpdateProduct request, CancellationToken cancellationToken)
    {
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == request.Id, cancellationToken);
        if (product is null)
        {
            return ProductErrors.NotFound(request.Id);
        }

        var updated = product.Update(request.Name, request.Description, request.Price, request.Currency, clock.GetUtcNow());
        if (updated.IsFailure)
        {
            return updated;
        }

        // Commit first, then evict: evicting before the commit would let a concurrent read re-cache the old row.
        await db.SaveChangesAsync(cancellationToken);
        await cache.RemoveAsync(ProductCache.Key(request.Id), cancellationToken);
        return Result.Success();
    }
}

internal sealed record UpdateProductRequest(string Name, string? Description, decimal Price, string Currency);

internal static class UpdateProductEndpoint
{
    public static void Map(RouteGroupBuilder products) =>
        products.MapPut("/{id:guid}", async (Guid id, UpdateProductRequest body, ISender sender, CancellationToken ct) =>
                (await sender.Send(new UpdateProduct(id, body.Name, body.Description, body.Price, body.Currency), ct)).Match(Results.NoContent))
            .RequireAuthorization(AuthorizationPolicies.Admin)
            .WithName(nameof(UpdateProduct))
            .WithSummary("Replace a product's name, description and price")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);
}
