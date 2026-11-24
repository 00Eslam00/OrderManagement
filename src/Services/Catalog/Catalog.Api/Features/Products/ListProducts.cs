using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Application.Paging;
using BuildingBlocks.Domain;
using BuildingBlocks.Web;
using Catalog.Api.Data;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Catalog.Api.Features.Products;

public sealed record ListProducts(string? Search, bool IncludeInactive = false, int Page = 1, int PageSize = 20)
    : IQuery<PagedResult<ProductDto>>;

internal sealed class ListProductsValidator : AbstractValidator<ListProducts>
{
    public ListProductsValidator()
    {
        RuleFor(x => x.Search).MaximumLength(100);
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

/// <summary>Not cached: result sets vary by search and page, and listings tolerate a database round trip.</summary>
internal sealed class ListProductsHandler(CatalogDbContext db) : IQueryHandler<ListProducts, PagedResult<ProductDto>>
{
    public async Task<Result<PagedResult<ProductDto>>> Handle(ListProducts request, CancellationToken cancellationToken)
    {
        var query = db.Products.AsNoTracking();

        if (!request.IncludeInactive)
        {
            query = query.Where(p => p.IsActive);
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            var sku = term.ToUpperInvariant();
            query = query.Where(p => p.Name.Contains(term) || p.Sku == sku);
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(p => p.Name).ThenBy(p => p.Id)
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(p => new ProductDto(p.Id, p.Sku, p.Name, p.Description, p.Price, p.Currency, p.IsActive, p.UpdatedAt))
            .ToListAsync(cancellationToken);

        return new PagedResult<ProductDto>(items, request.Page, request.PageSize, total);
    }
}

internal static class ListProductsEndpoint
{
    public static void Map(RouteGroupBuilder products) =>
        products.MapGet("/", async (ISender sender, CancellationToken ct, string? search, bool includeInactive = false, int page = 1, int pageSize = 20) =>
                (await sender.Send(new ListProducts(search, includeInactive, page, pageSize), ct)).Match(Results.Ok))
            .AllowAnonymous() // public browsing
            .WithName(nameof(ListProducts))
            .WithSummary("Search products by name or exact SKU, ordered by name")
            .Produces<PagedResult<ProductDto>>()
            .ProducesValidationProblem();
}
