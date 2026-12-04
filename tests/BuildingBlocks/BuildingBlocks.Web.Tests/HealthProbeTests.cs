using System.Net;
using System.Text.Json;
using BuildingBlocks.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using TestSupport;

namespace BuildingBlocks.Web.Tests;

/// <summary>
/// Liveness ("restart me if this fails") must not depend on anything outside the process, or a database outage
/// restarts every pod. Readiness ("send me traffic") checks dependencies and flips off when shutdown starts.
/// </summary>
public sealed class HealthProbeTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(TestTokens.Instance.ServiceSettings);
        builder.AddServiceDefaults();
        builder.Services.AddHealthChecks()
            .AddCheck("database", () => HealthCheckResult.Unhealthy("Cannot open a connection"))
            .AddCheck("broker", () => HealthCheckResult.Healthy("Consuming"));

        _app = builder.Build();
        _app.UseServiceDefaults("Test API");
        await _app.StartAsync(Ct);
        _client = _app.GetTestClient();
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    [Fact]
    public async Task Liveness_does_not_depend_on_other_systems()
    {
        var response = await _client.GetAsync("/health/live", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("/health/ready")]
    [InlineData("/health")]
    public async Task Readiness_fails_when_a_dependency_is_down_and_says_which(string path)
    {
        var response = await _client.GetAsync(path, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        body.GetProperty("status").GetString().ShouldBe("Unhealthy");
        var checks = body.GetProperty("checks").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!);
        checks["database"].GetProperty("status").GetString().ShouldBe("Unhealthy");
        checks["database"].GetProperty("description").GetString().ShouldBe("Cannot open a connection");
        checks["broker"].GetProperty("status").GetString().ShouldBe("Healthy");
        checks.ShouldContainKey("shutdown");
    }

    [Fact]
    public async Task Readiness_reports_unhealthy_once_shutdown_has_started()
    {
        using var stopping = new CancellationTokenSource();
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        lifetime.ApplicationStopping.Returns(stopping.Token);
        var check = new ShutdownHealthCheck(lifetime);

        (await check.CheckHealthAsync(new HealthCheckContext(), Ct)).Status.ShouldBe(HealthStatus.Healthy);
        await stopping.CancelAsync();
        (await check.CheckHealthAsync(new HealthCheckContext(), Ct)).Status.ShouldBe(HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task A_degraded_dependency_keeps_the_instance_ready_and_shows_in_the_report()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(TestTokens.Instance.ServiceSettings);
        builder.AddServiceDefaults();
        builder.Services.AddHealthChecks().AddCheck("broker", () => HealthCheckResult.Degraded("No open connection to RabbitMQ"));
        await using var app = builder.Build();
        app.UseServiceDefaults("Test API");
        await app.StartAsync(Ct);

        var response = await app.GetTestClient().GetAsync("/health/ready", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, "a broker outage must not pull an instance that can still take work");
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        body.GetProperty("status").GetString().ShouldBe("Degraded");
    }
}
