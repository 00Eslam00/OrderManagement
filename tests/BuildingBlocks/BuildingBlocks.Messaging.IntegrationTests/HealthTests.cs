using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.Messaging.IntegrationTests;

public sealed class HealthTests(MessagingFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IOptions<RabbitMqOptions> Options(bool enabled = true) =>
        Microsoft.Extensions.Options.Options.Create(new RabbitMqOptions { Enabled = enabled, ServiceName = "probe" });

    [Fact]
    public async Task A_service_consuming_its_queue_is_ready()
    {
        var report = await fixture.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(Ct);

        report.Entries["rabbitmq"].Status.ShouldBe(HealthStatus.Healthy);
    }

    [Fact]
    public async Task A_service_whose_consumer_has_not_started_is_not_ready()
    {
        var check = new RabbitMqHealthCheck(new RabbitMqReadiness(), fixture.Services.GetRequiredService<RabbitMqConnection>(), Options());

        var result = await check.CheckHealthAsync(new HealthCheckContext(), Ct);

        result.Status.ShouldBe(HealthStatus.Unhealthy);
        result.Description.ShouldBe("Not consuming yet");
    }

    [Fact]
    public async Task A_lost_broker_connection_makes_the_service_unready()
    {
        var neverConnected = new RabbitMqConnection(
            fixture.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(), Options(), NullLogger<RabbitMqConnection>.Instance);
        var ready = new RabbitMqReadiness();
        ready.MarkReady();

        var result = await new RabbitMqHealthCheck(ready, neverConnected, Options()).CheckHealthAsync(new HealthCheckContext(), Ct);

        result.Status.ShouldBe(HealthStatus.Unhealthy);
        result.Description.ShouldBe("No open connection to RabbitMQ");
    }

    [Fact]
    public async Task A_service_with_rabbitmq_switched_off_is_not_held_back_by_it()
    {
        var check = new RabbitMqHealthCheck(new RabbitMqReadiness(), fixture.Services.GetRequiredService<RabbitMqConnection>(), Options(enabled: false));

        (await check.CheckHealthAsync(new HealthCheckContext(), Ct)).Status.ShouldBe(HealthStatus.Healthy);
    }
}
