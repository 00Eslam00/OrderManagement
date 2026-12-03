using System.Diagnostics;
using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Trace;
using TestSupport;

namespace BuildingBlocks.Web.Tests;

/// <summary>AddServiceDefaults gives every service the same traces, metrics and logs, exported over OTLP.</summary>
public sealed class TelemetryTests : IAsyncLifetime
{
    private readonly LockedList<Activity> _exported = [];
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(TestTokens.Instance.ServiceSettings);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["OTEL_SERVICE_NAME"] = "probe" });
        builder.AddServiceDefaults();
        builder.Services.ConfigureOpenTelemetryTracerProvider(t => t.AddInMemoryExporter(_exported));

        _app = builder.Build();
        _app.UseServiceDefaults("Test API");
        _app.MapGet("/api/probe", () => "ok").AllowAnonymous();
        _app.MapGet("/api/handles-a-message", () =>
        {
            using var _ = MessagingTelemetry.StartProcess("rabbitmq", "probe", "tests.probe.v1", Guid.NewGuid(), traceParent: null);
            return "ok";
        }).AllowAnonymous();

        await _app.StartAsync(Ct);
        _client = _app.GetTestClient();
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    /// <summary>Server spans end just after TestServer hands back the response, so wait for the ones expected.</summary>
    private async Task<List<Activity>> SpansIncluding(params string[] names)
    {
        for (var i = 0; i < 100; i++)
        {
            _app.Services.GetRequiredService<TracerProvider>().ForceFlush();
            var spans = _exported.Snapshot();

            if (names.All(n => spans.Any(s => s.DisplayName == n)))
            {
                return spans;
            }

            await Task.Delay(20, Ct);
        }

        throw new TimeoutException($"Spans not exported: {string.Join(", ", names)}");
    }

    [Theory]
    [InlineData("Ordering.Api", "ordering")]
    [InlineData("Gateway.Api", "gateway")]
    [InlineData("Tracking.Api", "tracking")]
    [InlineData("worker", "worker")]
    public void The_service_name_defaults_to_the_application_name_without_the_api_suffix(string applicationName, string expected) =>
        Telemetry.ServiceNameFor(applicationName).ShouldBe(expected);

    [Fact]
    public void The_resource_identifies_the_service()
    {
        var resource = _app.Services.GetRequiredService<TracerProvider>().GetResource();
        var attributes = resource.Attributes.ToDictionary(a => a.Key, a => a.Value);

        attributes["service.name"].ShouldBe("probe");
        attributes["service.namespace"].ShouldBe("oms");
        attributes["deployment.environment.name"].ShouldBe("Development");
    }

    [Fact]
    public async Task Requests_are_traced_but_health_probes_are_not()
    {
        (await _client.GetAsync("/api/probe", Ct)).EnsureSuccessStatusCode();
        await _client.GetAsync("/health/live", Ct);
        await _client.GetAsync("/health/ready", Ct);

        var spans = await SpansIncluding("GET /api/probe");
        spans.ShouldContain(s => s.Kind == ActivityKind.Server && s.DisplayName == "GET /api/probe");
        spans.ShouldNotContain(s => (s.GetTagItem("url.path") as string ?? string.Empty).StartsWith("/health", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Messaging_spans_are_exported_inside_the_request_trace()
    {
        (await _client.GetAsync("/api/handles-a-message", Ct)).EnsureSuccessStatusCode();

        var spans = await SpansIncluding("GET /api/handles-a-message", "process tests.probe.v1");
        var request = spans.Single(s => s.DisplayName == "GET /api/handles-a-message");
        var process = spans.Single(s => s.DisplayName == "process tests.probe.v1");
        process.TraceId.ShouldBe(request.TraceId);
    }
}

/// <summary>The in-memory exporter adds from the export thread while tests read.</summary>
internal sealed class LockedList<T> : System.Collections.ObjectModel.Collection<T>
{
    private readonly Lock _gate = new();

    public List<T> Snapshot()
    {
        lock (_gate)
        {
            return [.. Items];
        }
    }

    protected override void InsertItem(int index, T item)
    {
        lock (_gate)
        {
            base.InsertItem(index, item);
        }
    }
}
