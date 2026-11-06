using BuildingBlocks.Persistence;
using BuildingBlocks.Web;
using Payment.Api.Data;
using Payment.Api.Features;
using Payment.Api.Gateway;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

// Payment is message-driven: AuthorizePayment / RefundPayment arrive from the order saga over RabbitMQ.
builder.Services.AddCqrs(typeof(Program).Assembly);
builder.Services.AddServiceDbContext<PaymentDbContext>("Payment", PaymentDbContext.Schema);
builder.Services.AddRabbitMqMessaging<PaymentDbContext>(
    "payment",
    contractAssemblies: [typeof(Contracts.Payment.AuthorizePayment).Assembly],
    handlerAssemblies: [typeof(Program).Assembly]);

builder.Services.AddOptions<PaymentGatewayOptions>().BindConfiguration(PaymentGatewayOptions.Section);
builder.Services.AddSingleton<IPaymentGateway, SimulatedPaymentGateway>();

var app = builder.Build();

app.UseServiceDefaults("Payment API");

if (app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
{
    await app.Services.MigrateDatabaseAsync<PaymentDbContext>();
}

app.MapPaymentEndpoints();

await app.RunAsync();

/// <summary>Exposed for WebApplicationFactory in tests.</summary>
public partial class Program;
