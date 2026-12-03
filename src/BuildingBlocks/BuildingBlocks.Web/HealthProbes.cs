using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;

namespace BuildingBlocks.Web;

/// <summary>
/// Kubernetes-style probes (ADR-0016):
/// <list type="bullet">
/// <item><c>/health/live</c>: the process is up and serving. Runs no checks, so an outage of SQL Server or a broker
/// never makes the orchestrator restart every replica.</item>
/// <item><c>/health/ready</c> (and <c>/health</c>): every registered check (database, RabbitMQ consumer, Kafka
/// consumer, shutdown). Unready replicas are taken out of load balancing (Kubernetes, the gateway's active checks).</item>
/// </list>
/// </summary>
public static class HealthProbes
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapHealthProbes(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();

        var ready = new HealthCheckOptions { ResponseWriter = WriteReportAsync };
        endpoints.MapHealthChecks("/health/ready", ready).AllowAnonymous();
        endpoints.MapHealthChecks("/health", ready).AllowAnonymous();
        return endpoints;
    }

    private static Task WriteReportAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";
        return context.Response.WriteAsync(JsonSerializer.Serialize(
            new
            {
                status = report.Status.ToString(),
                totalMilliseconds = report.TotalDuration.TotalMilliseconds,
                checks = report.Entries.Select(e => new
                {
                    name = e.Key,
                    status = e.Value.Status.ToString(),
                    description = e.Value.Description,
                    milliseconds = e.Value.Duration.TotalMilliseconds,
                }),
            },
            Json));
    }
}

/// <summary>
/// Unready from the moment shutdown starts, so load balancers stop routing new work here while in-flight requests
/// and messages drain (see the graceful shutdown notes in ADR-0016).
/// </summary>
public sealed class ShutdownHealthCheck(IHostApplicationLifetime lifetime) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(lifetime.ApplicationStopping.IsCancellationRequested
            ? HealthCheckResult.Unhealthy("Shutting down")
            : HealthCheckResult.Healthy());
}
