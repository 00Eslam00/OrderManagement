using BuildingBlocks.Persistence;
using BuildingBlocks.Web;
using Catalog.Api.Data;
using Catalog.Api.Features.Products;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.DependencyInjection.Extensions;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

// Catalog is a vertical-slice service: each feature file holds its request, validator, handler and endpoint.
builder.Services.AddCqrs(typeof(Program).Assembly);
builder.Services.AddServiceDbContext<CatalogDbContext>("Catalog", CatalogDbContext.Schema);
builder.Services.TryAddSingleton(TimeProvider.System);

// HybridCache = in-process L1 + Redis L2 (picked up automatically as the IDistributedCache).
builder.Services.AddStackExchangeRedisCache(_ => { });
builder.Services.AddOptions<RedisCacheOptions>().Configure<IConfiguration>((options, config) =>
{
    options.Configuration = config.GetConnectionString("Redis")
        ?? throw new InvalidOperationException("Connection string 'Redis' is not configured.");
    options.InstanceName = "catalog:";
});
builder.Services.AddHybridCache();

var app = builder.Build();

app.UseServiceDefaults("Catalog API");

if (app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
{
    await app.Services.MigrateDatabaseAsync<CatalogDbContext>();
}

app.MapProductEndpoints();

await app.RunAsync();

/// <summary>Exposed for WebApplicationFactory in integration tests.</summary>
public partial class Program;
