using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.Messaging;

/// <summary>
/// Ready once the service queue is being consumed over an open connection. While the client is recovering a lost
/// connection the service is unready, so it gets no new HTTP work it couldn't follow up on.
/// </summary>
public sealed class RabbitMqHealthCheck(RabbitMqReadiness readiness, RabbitMqConnection connection, IOptions<RabbitMqOptions> options) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(
            !options.Value.Enabled ? HealthCheckResult.Healthy("RabbitMQ is disabled")
            : !readiness.Ready.IsCompletedSuccessfully ? HealthCheckResult.Unhealthy("Not consuming yet")
            : !connection.IsOpen ? HealthCheckResult.Unhealthy("No open connection to RabbitMQ")
            : HealthCheckResult.Healthy());
}
