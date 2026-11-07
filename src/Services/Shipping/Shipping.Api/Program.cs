using BuildingBlocks.Persistence;
using BuildingBlocks.Web;
using Shipping.Api.Courier;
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

// Kafka: shipment status changes (via the outbox) and courier GPS (direct) for tracking and delivery.
builder.Services.AddKafkaStreaming<ShippingDbContext>(
    "shipping",
    contractAssemblies: [typeof(Contracts.Shipping.CreateShipment).Assembly],
    handlerAssemblies: [typeof(Program).Assembly]);

builder.Services.AddOptions<CourierOptions>().BindConfiguration(CourierOptions.Section);
builder.Services.AddHostedService<CourierSimulatorWorker>();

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
