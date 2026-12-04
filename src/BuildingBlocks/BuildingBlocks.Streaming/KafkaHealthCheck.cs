using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace BuildingBlocks.Streaming;

/// <summary>
/// Healthy once the consumer has joined its group and been given its partitions (or consumes nothing); Degraded
/// until then, which keeps the instance ready (ADR-0018). A broker outage later doesn't flip it: consumption simply
/// pauses and resumes from the committed offsets.
/// </summary>
public sealed class KafkaHealthCheck(KafkaReadiness readiness) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(readiness.Ready.IsCompletedSuccessfully
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Degraded("Waiting for partition assignment"));
}
