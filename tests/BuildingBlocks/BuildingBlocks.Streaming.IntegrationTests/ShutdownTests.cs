using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BuildingBlocks.Streaming.IntegrationTests;

public sealed class ShutdownTests(StreamingFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Stopping_the_service_finishes_the_event_in_hand_and_commits_its_offset()
    {
        var group = $"tests-drain-{Guid.NewGuid():N}"[..20];
        SlowStreamHandler.BlockingGroup = group;
        var host = await fixture.StartHost(group);
        var key = Guid.NewGuid();
        try
        {
            await using (var scope = fixture.Primary.Services.CreateAsyncScope())
            {
                scope.ServiceProvider.GetRequiredService<BuildingBlocks.Application.Messaging.Integration.IMessageOutbox>()
                    .Stream(new SlowTracked(key), key.ToString());
                await scope.ServiceProvider.GetRequiredService<StreamDbContext>().SaveChangesAsync(Ct);
            }

            await SlowStreamHandler.Started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

            using var shutdownTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var stopping = host.StopAsync(shutdownTimeout.Token);
            await Task.Delay(500, Ct);
            stopping.IsCompleted.ShouldBeFalse("shutdown waits for the event being handled");

            SlowStreamHandler.Release.TrySetResult();
            await stopping;

            (await StreamingFixture.Observations(host, key)).ShouldHaveSingleItem().Source.ShouldBe("slow");
            (await fixture.CommittedOffsets(group, "test-slow")).ShouldBeGreaterThan(0);
        }
        finally
        {
            SlowStreamHandler.Release.TrySetResult();
        }
    }
}
