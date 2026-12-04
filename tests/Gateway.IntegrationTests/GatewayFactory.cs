using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using TestSupport;

[assembly: AssemblyFixture(typeof(Gateway.IntegrationTests.GatewayFactory))]

namespace Gateway.IntegrationTests;

/// <summary>
/// The real gateway (its own appsettings routes) in front of one stub backend on a real port. Each cluster's
/// destination gets a path prefix (/identity/, /ordering/, ...), so the stub's echo shows which service a request
/// reached. Rate limits are lowered so tests can trip them.
/// </summary>
public sealed class GatewayFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const int PerUserLimit = 5;
    public const int AuthLimit = 3;

    private static readonly string[] Clusters = ["identity", "ordering", "catalog", "inventory", "payment", "shipping", "tracking"];

    private WebApplication _backend = null!;
    private string _backendAddress = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _backend = builder.Build();

        // Readiness probes from the gateway's active health checks; a test can make one service report unready.
        _backend.MapGet("/{cluster}/health/ready", (string cluster) =>
            Unready.TryGetValue(cluster, out var unready) && unready ? Results.StatusCode(503) : Results.Ok());

        // Echoes what arrived, so tests can assert on routing and forwarded headers.
        _backend.Map("/{**path}", (HttpContext context) => Results.Json(new
        {
            path = context.Request.Path.Value,
            query = context.Request.QueryString.Value,
            method = context.Request.Method,
            authorization = context.Request.Headers.Authorization.ToString(),
            correlationId = context.Request.Headers["X-Correlation-Id"].ToString(),
            forwardedFor = context.Request.Headers["X-Forwarded-For"].ToString(),
        }));

        await _backend.StartAsync();
        _backendAddress = _backend.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        _ = Server;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _backend.DisposeAsync();
    }

    /// <summary>Services (clusters) whose stub reports unready on /health/ready.</summary>
    public static System.Collections.Concurrent.ConcurrentDictionary<string, bool> Unready { get; } = new();

    public static async Task Eventually(Func<Task<bool>> condition, string because, int timeoutMs = 10_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        throw new TimeoutException($"Timed out waiting until {because}.");
    }

    public static async Task<JsonElement> Echo(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        foreach (var cluster in Clusters)
        {
            builder.UseSetting($"ReverseProxy:Clusters:{cluster}:Destinations:primary:Address", $"{_backendAddress}/{cluster}/");
            builder.UseSetting($"ReverseProxy:Clusters:{cluster}:HealthCheck:Active:Interval", "00:00:00.200");
        }

        builder.UseSetting("Gateway:RateLimits:PerUser:PermitLimit", PerUserLimit.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("Gateway:TrustedProxies:0", TrustedProxyNetwork);
        builder.UseSetting("Gateway:RateLimits:Auth:PermitLimit", AuthLimit.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var (key, value) in TestTokens.Instance.ServiceSettings)
        {
            builder.UseSetting(key, value);
        }

        // TestServer has no real client address; let a test choose one (test-only, never in the gateway itself).
        builder.ConfigureTestServices(services => services.AddSingleton<IStartupFilter, ClientAddressFromHeader>());
    }

    public const string ClientIpHeader = "X-Test-Client-Ip";

    /// <summary>Where the gateway's proxies (nginx, the cluster's load balancer) live in these tests.</summary>
    public const string TrustedProxyNetwork = "10.0.0.0/8";

    private sealed class ClientAddressFromHeader : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (IPAddress.TryParse(context.Request.Headers[ClientIpHeader], out var address))
                {
                    context.Connection.RemoteIpAddress = address;
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }
}

internal static class HttpContentJson
{
    public static Task<T?> ReadFromJsonAsync<T>(this HttpContent content) =>
        System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<T>(content, TestContext.Current.CancellationToken);
}
