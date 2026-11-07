using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Messaging.IntegrationTests;

public sealed class MessagingTests(MessagingFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Observed? PongFor(Guid orderId) =>
        fixture.PublishedEvents.FirstOrDefault(e => e.Type == "tests.pong.v1" && e.Body.Contains(orderId.ToString(), StringComparison.Ordinal));

    [Fact]
    public async Task Outbox_messages_are_published_after_the_transaction_commits()
    {
        var orderId = Guid.NewGuid();

        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IMessageOutbox>().Publish(new Pong(orderId, "hello"), correlationId: orderId);
            await scope.ServiceProvider.GetRequiredService<TestDbContext>().SaveChangesAsync(Ct);
        }

        var pong = await MessagingFixture.Eventually(() => PongFor(orderId), "the pong is published");
        pong.CorrelationId.ShouldBe(orderId.ToString());
        Guid.TryParse(pong.MessageId, out _).ShouldBeTrue();
        pong.Body.ShouldContain("\"text\":\"hello\"");
    }

    [Fact]
    public async Task Nothing_is_published_when_the_transaction_does_not_commit()
    {
        var orderId = Guid.NewGuid();

        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IMessageOutbox>().Publish(new Pong(orderId, "never"));
            // No SaveChanges: the unit of work is abandoned.
        }

        await Task.Delay(1000, Ct);
        PongFor(orderId).ShouldBeNull();

        await using var check = fixture.Services.CreateAsyncScope();
        (await check.ServiceProvider.GetRequiredService<TestDbContext>().Set<OutboxMessage>()
            .AnyAsync(m => m.Payload.Contains(orderId.ToString()), Ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task Stream_events_get_their_topic_and_key_in_the_outbox_and_never_reach_rabbitmq()
    {
        var orderId = Guid.NewGuid();

        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IMessageOutbox>().Stream(new WidgetTracked(orderId, 1), partitionKey: orderId.ToString());
            await scope.ServiceProvider.GetRequiredService<TestDbContext>().SaveChangesAsync(Ct);
        }

        await Task.Delay(1000, Ct);
        await using var check = fixture.Services.CreateAsyncScope();
        var row = await check.ServiceProvider.GetRequiredService<TestDbContext>().Set<OutboxMessage>()
            .SingleAsync(m => m.Payload.Contains(orderId.ToString()), Ct);
        row.Topic.ShouldBe("test-stream");
        row.PartitionKey.ShouldBe(orderId.ToString());
        row.ProcessedAt.ShouldBeNull(); // left for the Kafka relay
        fixture.PublishedEvents.ShouldNotContain(e => e.Body.Contains(orderId.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Stream_events_cannot_be_published_to_rabbitmq_and_broker_messages_cannot_be_streamed()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<IMessageOutbox>();

        Should.Throw<InvalidOperationException>(() => outbox.Publish(new WidgetTracked(Guid.NewGuid(), 1))).Message.ShouldContain(nameof(IMessageOutbox.Stream));
        Should.Throw<InvalidOperationException>(() => outbox.Stream(new Pong(Guid.NewGuid(), "x"), "key")).Message.ShouldContain("no topic");
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Commands_are_handled_and_replies_inherit_correlation_and_causation()
    {
        var orderId = Guid.NewGuid();

        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IMessageOutbox>().Send(new Ping(orderId, "ping"), correlationId: orderId);
            await scope.ServiceProvider.GetRequiredService<TestDbContext>().SaveChangesAsync(Ct);
        }

        var pong = await MessagingFixture.Eventually(() => PongFor(orderId), "the handler replies");
        pong.Body.ShouldContain("\"text\":\"PING\"");
        pong.CorrelationId.ShouldBe(orderId.ToString());
        pong.Header("causation-id").ShouldNotBeNullOrEmpty();
        (await fixture.CountWidgets(orderId)).ShouldBe(1);
    }

    [Fact]
    public async Task A_redelivered_message_is_processed_only_once()
    {
        var orderId = Guid.NewGuid();
        var messageId = Guid.NewGuid();
        var json = $$"""{"orderId":"{{orderId}}","text":"dup"}""";

        await fixture.PublishRawToServiceQueue("tests.ping.v1", messageId, json);
        await fixture.PublishRawToServiceQueue("tests.ping.v1", messageId, json);

        await MessagingFixture.Eventually(() => PongFor(orderId), "the first copy is handled");
        await Task.Delay(1000, Ct);
        (await fixture.CountWidgets(orderId)).ShouldBe(1);
        fixture.PublishedEvents.Count(e => e.Type == "tests.pong.v1" && e.Body.Contains(orderId.ToString(), StringComparison.Ordinal)).ShouldBe(1);
    }

    [Fact]
    public async Task Transient_failures_are_retried_and_failed_attempts_roll_back()
    {
        var orderId = Guid.NewGuid();
        await fixture.PublishRawToServiceQueue("tests.flaky.v1", Guid.NewGuid(), $$"""{"orderId":"{{orderId}}","failTimes":2}""");

        await MessagingFixture.Eventually(
            () => FlakyHandler.Attempts.TryGetValue(orderId, out var n) && n == 3 ? "done" : null,
            "the third attempt succeeds");
        await Task.Delay(500, Ct);

        // Rows written by the two failed attempts were rolled back with their transactions.
        (await fixture.CountWidgets(orderId)).ShouldBe(1);
    }

    [Fact]
    public async Task A_message_that_keeps_failing_is_dead_lettered_after_the_retry_tiers()
    {
        var orderId = Guid.NewGuid();
        await fixture.PublishRawToServiceQueue("tests.flaky.v1", Guid.NewGuid(), $$"""{"orderId":"{{orderId}}","failTimes":100}""");

        var dead = await MessagingFixture.Eventually(
            () => fixture.DeadLetters.FirstOrDefault(d => d.Body.Contains(orderId.ToString(), StringComparison.Ordinal)),
            "the message reaches the dead-letter queue");

        FlakyHandler.Attempts[orderId].ShouldBe(3); // first try + two retry tiers
        dead.Header("x-retry-count").ShouldBe("2");
        dead.Header("x-exception").ShouldContain("Simulated failure 3");
        (await fixture.CountWidgets(orderId)).ShouldBe(0);
    }

    [Fact]
    public async Task Unknown_message_types_are_dead_lettered_immediately()
    {
        var marker = Guid.NewGuid().ToString();

        await fixture.PublishRawToServiceQueue("tests.no-such-message.v1", Guid.NewGuid(), $$"""{"marker":"{{marker}}"}""");

        var dead = await MessagingFixture.Eventually(
            () => fixture.DeadLetters.FirstOrDefault(d => d.Body.Contains(marker, StringComparison.Ordinal)),
            "the unknown message is dead-lettered");
        dead.Header("x-dead-letter-reason").ShouldContain("Unknown message type");
    }

    [Fact]
    public async Task Malformed_payloads_are_dead_lettered_without_retrying()
    {
        var marker = Guid.NewGuid().ToString("N");

        await fixture.PublishRawToServiceQueue("tests.ping.v1", Guid.NewGuid(), "{ not json " + marker);

        var dead = await MessagingFixture.Eventually(
            () => fixture.DeadLetters.FirstOrDefault(d => d.Body.Contains(marker, StringComparison.Ordinal)),
            "the malformed message is dead-lettered");
        dead.Header("x-retry-count").ShouldBe(string.Empty);
        dead.Header("x-dead-letter-reason").ShouldContain("could not be deserialized");
    }
}
