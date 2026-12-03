using BuildingBlocks.Application.Messaging.Integration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace BuildingBlocks.Web;

/// <summary>
/// OpenTelemetry for every service (ADR-0015): traces (ASP.NET Core, HttpClient, SQL, RabbitMQ/Kafka via
/// <see cref="MessagingTelemetry"/>), metrics (HTTP, runtime, messaging, SignalR connections, rate limiting) and logs.
/// Everything is exported over OTLP to the collector when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set; without it
/// (tests, a bare <c>dotnet run</c>) nothing is exported. Standard <c>OTEL_*</c> variables keep working.
/// </summary>
public static class Telemetry
{
    public const string ServiceNamespace = "oms";

    private static readonly string[] Meters =
    [
        MessagingTelemetry.Name,
        "Microsoft.AspNetCore.Http.Connections", // SignalR / WebSocket connections
        "Microsoft.AspNetCore.RateLimiting",
        "Microsoft.AspNetCore.Diagnostics",       // unhandled exceptions
        "Microsoft.AspNetCore.Authentication",
    ];

    /// <summary>"Ordering.Api" becomes "ordering": the name shown in Jaeger, Grafana and Seq.</summary>
    public static string ServiceNameFor(string applicationName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationName);
        var name = applicationName.EndsWith(".Api", StringComparison.OrdinalIgnoreCase) ? applicationName[..^4] : applicationName;
        return name.ToLowerInvariant();
    }

    public static WebApplicationBuilder AddServiceTelemetry(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var serviceName = builder.Configuration["OTEL_SERVICE_NAME"] ?? ServiceNameFor(builder.Environment.ApplicationName);
        var version = typeof(Telemetry).Assembly.GetName().Version?.ToString() ?? "0.0.0";

        builder.Logging.AddOpenTelemetry(logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = true;
        });

        var otel = builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(serviceName, ServiceNamespace, version)
                .AddAttributes([new("deployment.environment.name", builder.Environment.EnvironmentName)]))
            .WithTracing(tracing => tracing
                .AddSource(MessagingTelemetry.Name)
                .AddAspNetCoreInstrumentation(o =>
                {
                    o.Filter = context => !IsProbe(context.Request.Path);
                    o.RecordException = true;
                })
                .AddHttpClientInstrumentation(o => o.RecordException = true)
                .AddSqlClientInstrumentation())
            .WithMetrics(metrics => metrics
                .AddMeter(Meters)
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation());

        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            otel.UseOtlpExporter();
        }

        return builder;
    }

    private static bool IsProbe(PathString path) => path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase);
}
