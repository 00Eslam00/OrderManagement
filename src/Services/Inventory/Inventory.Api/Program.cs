using BuildingBlocks.Web;
using Inventory.Api.Endpoints;
using Inventory.Application;
using Inventory.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services
    .AddInventoryApplication()
    .AddInventoryInfrastructure();

var app = builder.Build();

app.UseServiceDefaults("Inventory API");

if (app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
{
    await app.Services.MigrateInventoryDatabaseAsync();
}

app.MapInventoryEndpoints();

await app.RunAsync();

/// <summary>Exposed for WebApplicationFactory in integration tests.</summary>
public partial class Program;
