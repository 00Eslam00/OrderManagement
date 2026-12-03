using Microsoft.Extensions.Hosting;

namespace BuildingBlocks.Messaging.IntegrationTests;

/// <summary>
/// On SIGTERM a service stops taking deliveries, lets in-flight messages finish within the shutdown timeout, and only
/// hands back (requeues) what doesn't finish in time. Nothing is lost either way; draining just avoids redoing work.
/// Runs alone: each extra instance binds its queue to every test command, so it would also receive copies of other
/// tests' commands while it runs.
/// </summary>
[Collection(nameof(ShutdownTests))]
public sealed class ShutdownTests(MessagingFixture fixture)
{
    private static string SlowJson(Guid orderId) => $$"""{"orderId":"{{orderId}}"}""";

    [Fact]
    public async Task Stopping_the_service_lets_an_in_flight_message_finish_and_acks_it()
    {
        var queue = $"tests-drain-{Guid.NewGuid():N}"[..20];
        var host = await fixture.StartHost(queue);
        var orderId = Guid.NewGuid();
        await fixture.PublishRawToQueue(queue, "tests.slow.v1", Guid.NewGuid(), SlowJson(orderId));
        await SlowHandler.Started(orderId).WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

        using var shutdownTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var stopping = host.StopAsync(shutdownTimeout.Token);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        stopping.IsCompleted.ShouldBeFalse("shutdown waits for the in-flight message");

        SlowHandler.Release(orderId);
        await stopping;

        (await fixture.CountWidgets(orderId)).ShouldBe(1);
        (await fixture.TakeAll(queue)).ShouldNotContain(m => m.Type == "tests.slow.v1"); // acked, not handed back
    }

    [Fact]
    public async Task A_message_still_running_when_the_shutdown_timeout_expires_is_handed_back_to_the_queue()
    {
        var queue = $"tests-drain-{Guid.NewGuid():N}"[..20];
        var host = await fixture.StartHost(queue);
        var orderId = Guid.NewGuid();
        var messageId = Guid.NewGuid();
        await fixture.PublishRawToQueue(queue, "tests.slow.v1", messageId, SlowJson(orderId));
        await SlowHandler.Started(orderId).WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

        using var shutdownTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        await host.StopAsync(shutdownTimeout.Token);

        (await fixture.CountWidgets(orderId)).ShouldBe(0);
        var waiting = await fixture.TakeAll(queue);
        waiting.ShouldContain(m => m.MessageId == messageId.ToString(), "the unfinished message is back in the queue for the next instance");
    }
}

[CollectionDefinition(nameof(ShutdownTests), DisableParallelization = true)]
public sealed class RunsAlone;
