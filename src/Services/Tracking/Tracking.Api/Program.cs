using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Persistence;
using BuildingBlocks.Web;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using Tracking.Api.Data;
using Tracking.Api.Domain;
using Tracking.Api.Hubs;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

// Tracking reads the Kafka streams into a projection and pushes changes to browsers over SignalR.
builder.Services.AddCqrs(typeof(Program).Assembly);
builder.Services.AddServiceDbContext<TrackingDbContext>("Tracking", TrackingDbContext.Schema);
builder.Services.AddKafkaStreaming<TrackingDbContext>(
    "tracking",
    contractAssemblies: [typeof(Contracts.Ordering.OrderPlaced).Assembly],
    handlerAssemblies: [typeof(Program).Assembly]);

builder.Services.AddOptions<TrackingOptions>().BindConfiguration(TrackingOptions.Section);
builder.Services.AddSingleton<LocationPushThrottle>();
builder.Services.AddSingleton(TimeProvider.System);

// With several instances, a browser is connected to one while the event may be consumed by another: the Redis
// backplane relays group messages between them. Without Redis (single instance) SignalR works in-process.
var signalR = builder.Services.AddSignalR();
if (builder.Configuration.GetConnectionString("Redis") is { Length: > 0 } redis)
{
    signalR.AddStackExchangeRedis(redis, options => options.Configuration.ChannelPrefix = RedisChannel.Literal("oms-tracking"));
}

var app = builder.Build();

app.UseServiceDefaults("Tracking API");

if (app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
{
    await app.Services.MigrateDatabaseAsync<TrackingDbContext>();
}

app.MapHub<TrackingHub>("/hubs/tracking");

// The same snapshot over HTTP, for clients that can't (or don't yet) hold a SignalR connection.
app.MapGet("/api/v1/tracking/{orderId:guid}", async (Guid orderId, TrackingDbContext db, ICurrentUser user, CancellationToken ct) =>
    {
        var order = await db.TrackedOrders.AsNoTracking().FirstOrDefaultAsync(o => o.OrderId == orderId, ct);
        return order is not null && order.IsVisibleTo(user)
            ? Results.Ok(TrackingSnapshot.From(order))
            : Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Not Found", detail: $"Order '{orderId}' was not found.",
                extensions: new Dictionary<string, object?> { ["code"] = "Tracking.NotFound" });
    })
    .WithTags("Tracking")
    .WithName("GetTracking")
    .WithSummary("Current tracking snapshot of an order (own orders; staff: any)")
    .Produces<TrackingSnapshot>()
    .ProducesProblem(StatusCodes.Status404NotFound);

await app.RunAsync();

/// <summary>Exposed for WebApplicationFactory in tests.</summary>
public partial class Program;
