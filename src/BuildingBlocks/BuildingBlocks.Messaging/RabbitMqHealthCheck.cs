using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.Messaging;

/// <summary>
/// Healthy once the service queue is being consumed over an open connection. Before that, or while the client
/// recovers a lost connection, it is <em>Degraded</em>, not Unhealthy: the instance stays ready, because HTTP work
/// only writes to the outbox, which is relayed once the broker is back. Taking every instance out of rotation during a
/// broker outage would turn a delay into an outage (ADR-0018). The report still shows the problem.
/// </summary>
public sealed class RabbitMqHealthCheck(RabbitMqReadiness readiness, RabbitMqConnection connection, IOptions<RabbitMqOptions> options) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(
            !options.Value.Enabled ? HealthCheckResult.Healthy("RabbitMQ is disabled")
            : !readiness.Ready.IsCompletedSuccessfully ? HealthCheckResult.Degraded("Not consuming yet")
            : !connection.IsOpen ? HealthCheckResult.Degraded("No open connection to RabbitMQ")
            : HealthCheckResult.Healthy());
}
