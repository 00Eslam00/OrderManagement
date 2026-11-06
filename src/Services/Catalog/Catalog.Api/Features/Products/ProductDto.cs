using Catalog.Api.Domain;
using Microsoft.Extensions.Caching.Hybrid;

namespace Catalog.Api.Features.Products;

public sealed record ProductDto(
    Guid Id,
    string Sku,
    string Name,
    string? Description,
    decimal Price,
    string Currency,
    bool IsActive,
    DateTimeOffset UpdatedAt)
{
    public static ProductDto From(Product p) => new(p.Id, p.Sku, p.Name, p.Description, p.Price, p.Currency, p.IsActive, p.UpdatedAt);
}

/// <summary>
/// Cache-aside for single products. L1 (in-process) entries live briefly because another instance's update can
/// only evict its own L1 and the shared Redis (L2) entry.
/// </summary>
public static class ProductCache
{
    public static readonly HybridCacheEntryOptions EntryOptions = new()
    {
        Expiration = TimeSpan.FromMinutes(10),
        LocalCacheExpiration = TimeSpan.FromSeconds(30),
    };

    public static string Key(Guid id) => $"product:{id}";
}
