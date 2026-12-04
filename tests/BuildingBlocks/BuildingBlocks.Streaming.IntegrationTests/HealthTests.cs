using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace BuildingBlocks.Streaming.IntegrationTests;

public sealed class HealthTests(StreamingFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_consumer_with_its_partitions_assigned_is_ready()
    {
        var report = await fixture.Primary.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(Ct);

        report.Entries["kafka"].Status.ShouldBe(HealthStatus.Healthy);
    }

    [Fact]
    public async Task A_consumer_still_joining_its_group_is_degraded_but_keeps_serving()
    {
        var result = await new KafkaHealthCheck(new KafkaReadiness()).CheckHealthAsync(new HealthCheckContext(), Ct);

        result.Status.ShouldBe(HealthStatus.Degraded);
        result.Description.ShouldBe("Waiting for partition assignment");
    }
}
