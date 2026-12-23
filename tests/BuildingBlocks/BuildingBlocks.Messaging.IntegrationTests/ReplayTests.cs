using RabbitMQ.Client;

namespace BuildingBlocks.Messaging.IntegrationTests;

/// <summary>
/// The operator's way back from the dead-letter queue (ADR-0018): once the cause is fixed, dead letters go back to
/// the service queue as if new, with a fresh set of retries.
/// </summary>
/// <remarks>
/// Runs alone and stops its service afterwards: the extra service binds the same commands, so while it runs other
/// tests' messages would be handled twice.
/// </remarks>
[Collection(nameof(ReplayTests))]
public sealed class ReplayTests(MessagingFixture fixture) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Each test gets its own service (and queues): nobody else consumes its dead-letter queue.
    private readonly string _service = $"replay-{Guid.NewGuid():N}"[..20];
    private IConnection _connection = null!;
    private Microsoft.Extensions.Hosting.IHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await fixture.StartHost(_service);
        _connection = await new ConnectionFactory { Uri = new Uri(fixture.RabbitMqConnectionString) }.CreateConnectionAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync();
        await _host.StopAsync();
    }

    [Fact]
    public async Task A_replayed_message_is_handled_again_with_a_fresh_set_of_retries()
    {
        var orderId = Guid.NewGuid();
        await DeadLetter($$"""{"orderId":"{{orderId}}","failTimes":1}""", retryCount: 2);

        var replayed = await DeadLetterQueueReplay.ReplayAsync(_connection, _service, max: 100, Ct);

        replayed.ShouldBe(1);

        // It fails once more: with its old retry count it would go straight back to the dead-letter queue.
        await MessagingFixture.Eventually(
            () => FlakyHandler.Attempts.TryGetValue(orderId, out var n) && n == 2 ? "done" : null,
            "the replayed message succeeds on its first retry");
        // The attempt is counted when the handler starts; its row exists once the transaction commits.
        await MessagingFixture.Eventually(
            async () => await fixture.CountWidgets(orderId) == 1 ? "committed" : null,
            "the successful attempt's row is committed");
        await Task.Delay(300, Ct);
        (await fixture.CountWidgets(orderId)).ShouldBe(1, "only the successful attempt's row survives");
        (await fixture.MessageCount(RabbitMqTopology.DeadLetterQueue(_service))).ShouldBe(0u);
    }

    [Fact]
    public async Task Listing_shows_why_each_message_failed_and_leaves_the_queue_untouched()
    {
        await DeadLetter("""{"orderId":"0193a6f0-0000-7000-8000-000000000001","failTimes":100}""", retryCount: 2);
        await DeadLetter("""{"orderId":"0193a6f0-0000-7000-8000-000000000002","failTimes":100}""", retryCount: 2);

        var listed = await DeadLetterQueueReplay.PeekAsync(_connection, _service, max: 10, Ct);

        listed.Count.ShouldBe(2);
        listed[0].Type.ShouldBe("tests.flaky.v1");
        listed[0].Reason.ShouldBe("Retries exhausted");
        listed[0].Exception.ShouldBe("InvalidOperationException: Simulated failure 3");
        listed[0].RetryCount.ShouldBe(2);
        listed[0].Body.ShouldContain("000000000001");
        (await fixture.MessageCount(RabbitMqTopology.DeadLetterQueue(_service))).ShouldBe(2u);
    }

    [Fact]
    public async Task A_message_that_still_fails_returns_to_the_queue_once_instead_of_looping()
    {
        var orderId = Guid.NewGuid();
        await DeadLetter($$"""{"orderId":"{{orderId}}","failTimes":100}""", retryCount: 2);

        // Replay takes only what was there when it started, so the message it sends back can't come round again.
        var replayed = await DeadLetterQueueReplay.ReplayAsync(_connection, _service, max: 100, Ct);
        replayed.ShouldBe(1);

        await MessagingFixture.Eventually(
            () => FlakyHandler.Attempts.TryGetValue(orderId, out var n) && n == 3 ? "done" : null,
            "the replayed message goes through every retry tier again");
        var back = await MessagingFixture.Eventually(
            async () => (await DeadLetterQueueReplay.PeekAsync(_connection, _service, max: 10, Ct)) is [var first, ..] ? first : null,
            "it is dead-lettered again");
        back.Reason.ShouldBe("Retries exhausted");
    }

    [Fact]
    public async Task Replay_stops_at_the_requested_number_of_messages()
    {
        for (var i = 0; i < 3; i++)
        {
            await DeadLetter($$"""{"orderId":"{{Guid.NewGuid()}}","failTimes":0}""", retryCount: 2);
        }

        (await DeadLetterQueueReplay.ReplayAsync(_connection, _service, max: 2, Ct)).ShouldBe(2);
        (await fixture.MessageCount(RabbitMqTopology.DeadLetterQueue(_service))).ShouldBe(1u);
    }

    private Task DeadLetter(string json, int retryCount) =>
        fixture.PublishRawToQueue(RabbitMqTopology.DeadLetterQueue(_service), "tests.flaky.v1", Guid.NewGuid(), json, new Dictionary<string, object?>
        {
            [MessageHeaders.RetryCount] = retryCount,
            [MessageHeaders.DeadLetterReason] = "Retries exhausted",
            [MessageHeaders.Exception] = "InvalidOperationException: Simulated failure 3",
        });
}

[CollectionDefinition(nameof(ReplayTests), DisableParallelization = true)]
public sealed class ReplayRunsAlone;
