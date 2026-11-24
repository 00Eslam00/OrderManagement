using BuildingBlocks.Web;
using Gateway.Api;

var builder = WebApplication.CreateBuilder(args);

// The gateway is the single public entry point. It routes, rate-limits and stamps correlation ids; it does NOT
// make authorization decisions: every service validates the token and enforces its own rules (defence in depth).
builder.AddServiceDefaults();
builder.Services.AddHealthChecks();
builder.Services.AddReverseProxy().LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));
builder.Services.AddGatewayRateLimiting();

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseServiceDefaults("Gateway"); // authentication runs here, so rate limits can partition by user
app.UseRateLimiter();
app.MapReverseProxy();

await app.RunAsync();

/// <summary>Exposed for WebApplicationFactory in tests.</summary>
public partial class Program;
