using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using BuildingBlocks.Web;
using Catalog.Api.Data;
using Catalog.Api.Domain;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Catalog.Api.Features.Products;

public sealed record CreateProduct(string Sku, string Name, string? Description, decimal Price, string Currency) : ICommand<Guid>;

internal sealed class CreateProductValidator : AbstractValidator<CreateProduct>
{
    public CreateProductValidator()
    {
        RuleFor(x => x.Sku).NotEmpty().MaximumLength(32);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Description).MaximumLength(2000);
        RuleFor(x => x.Price).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Currency).NotEmpty().Length(3);
    }
}

internal sealed class CreateProductHandler(CatalogDbContext db, TimeProvider clock) : ICommandHandler<CreateProduct, Guid>
{
    public async Task<Result<Guid>> Handle(CreateProduct request, CancellationToken cancellationToken)
    {
        var product = Product.Create(request.Sku, request.Name, request.Description, request.Price, request.Currency, clock.GetUtcNow());
        if (product.IsFailure)
        {
            return product.Error;
        }

        // The unique index is the real guard; this check just gives the common case a clean 409.
        if (await db.Products.AnyAsync(p => p.Sku == product.Value.Sku, cancellationToken))
        {
            return ProductErrors.DuplicateSku(product.Value.Sku);
        }

        db.Products.Add(product.Value);
        return product.Value.Id;
    }
}

internal static class CreateProductEndpoint
{
    public static void Map(RouteGroupBuilder products) =>
        products.MapPost("/", async (CreateProduct command, ISender sender, CancellationToken ct) =>
                (await sender.Send(command, ct)).Match(id => Results.Created($"{ProductEndpoints.Route}/{id}", new { id })))
            .RequireAuthorization(AuthorizationPolicies.Admin)
            .WithName(nameof(CreateProduct))
            .WithSummary("Add a product to the catalog")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict);
}
