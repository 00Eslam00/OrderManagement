using BuildingBlocks.Persistence;
using BuildingBlocks.Web;
using Payment.Api.Data;
using Payment.Api.Features;
using Microsoft.Extensions.Options;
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
builder.Services.AddSingleton<SimulatedPaymentGateway>();
builder.Services.AddSingleton<IPaymentGateway>(sp => new ResilientPaymentGateway(
    sp.GetRequiredService<SimulatedPaymentGateway>(),
    PaymentGatewayResilience.Build(
        sp.GetRequiredService<IOptions<PaymentGatewayOptions>>().Value.Resilience,
        sp.GetRequiredService<TimeProvider>(),
        sp.GetRequiredService<ILoggerFactory>().CreateLogger("Payment.Gateway"))));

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
