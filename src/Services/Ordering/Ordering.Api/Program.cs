using BuildingBlocks.Web;
using Ordering.Api.Endpoints;
using Ordering.Application;
using Ordering.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services
    .AddOrderingApplication()
    .AddOrderingInfrastructure();

var app = builder.Build();

app.UseServiceDefaults("Ordering API");

if (app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
{
    await app.Services.MigrateOrderingDatabaseAsync();
}

app.MapOrderEndpoints();

await app.RunAsync();

/// <summary>Exposed for WebApplicationFactory in integration tests.</summary>
public partial class Program;
