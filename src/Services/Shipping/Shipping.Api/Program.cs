using BuildingBlocks.Persistence;
using BuildingBlocks.Web;
using Shipping.Api.Data;
using Shipping.Api.Features;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

// Shipping is message-driven: CreateShipment arrives from the order saga over RabbitMQ.
builder.Services.AddCqrs(typeof(Program).Assembly);
builder.Services.AddServiceDbContext<ShippingDbContext>("Shipping", ShippingDbContext.Schema);
builder.Services.AddRabbitMqMessaging<ShippingDbContext>(
    "shipping",
    contractAssemblies: [typeof(Contracts.Shipping.CreateShipment).Assembly],
    handlerAssemblies: [typeof(Program).Assembly]);

var app = builder.Build();

app.UseServiceDefaults("Shipping API");

if (app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
{
    await app.Services.MigrateDatabaseAsync<ShippingDbContext>();
}

app.MapShipmentEndpoints();

await app.RunAsync();

/// <summary>Exposed for WebApplicationFactory in tests.</summary>
public partial class Program;
