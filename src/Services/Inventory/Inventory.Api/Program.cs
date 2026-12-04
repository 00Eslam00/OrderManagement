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

app.MapInventoryEndpoints();

await app.RunServiceAsync(services => services.MigrateInventoryDatabaseAsync());

/// <summary>Exposed for WebApplicationFactory in integration tests.</summary>
public partial class Program;
