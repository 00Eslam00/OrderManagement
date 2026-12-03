using System.Text;
using System.Text.Json;
using BuildingBlocks.Application.Messaging.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BuildingBlocks.Streaming.IntegrationTests;

public sealed class StreamingTests(StreamingFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task Stream(IHost host, params (object Event, Guid Key)[] events)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<IMessageOutbox>();
        foreach (var (message, key) in events)
        {
            outbox.Stream(message, key.ToString(), correlationId: key);
        }

        await scope.ServiceProvider.GetRequiredService<StreamDbContext>().SaveChangesAsync(Ct);
    }

    private static Task<List<Observation>> WhenCount(IHost host, Guid key, int count) =>
        StreamingFixture.Eventually(async () =>
        {
            var seen = await StreamingFixture.Observations(host, key);
            return seen.Count >= count ? seen : null;
        }, $"{count} events for {key} are projected");

    [Fact]
    public async Task Outbox_events_reach_kafka_keyed_with_an_envelope()
    {
        var key = Guid.NewGuid();

        await Stream(fixture.Primary, (new CounterIncremented(key, 1), key));

        var record = await StreamingFixture.Eventually(
            () => Task.FromResult(fixture.ReadAll("test-counters", TimeSpan.FromSeconds(2)).FirstOrDefault(r => r.Message.Key == key.ToString())),
            "the event is on the topic");
        var envelope = JsonSerializer.Deserialize<JsonElement>(record.Message.Value);
        envelope.GetProperty("type").GetString().ShouldBe("tests.counter-incremented.v1");
        envelope.GetProperty("correlationId").GetGuid().ShouldBe(key);
        envelope.GetProperty("payload").GetProperty("sequence").GetInt32().ShouldBe(1);
        Guid.TryParse(envelope.GetProperty("messageId").GetString(), out _).ShouldBeTrue();
        Encoding.UTF8.GetString(record.Message.Headers.GetLastBytes("type")).ShouldBe("tests.counter-incremented.v1");
    }

    [Fact]
    public async Task Events_with_the_same_key_are_consumed_in_the_order_they_were_written()
    {
        var keys = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToList();

        // Interleave keys across several transactions; partitions differ per key, order within a key must hold.
        for (var sequence = 1; sequence <= 10; sequence++)
        {
            await Stream(fixture.Primary, [.. keys.Select(k => ((object)new CounterIncremented(k, sequence), k))]);
        }

        foreach (var key in keys)
        {
            var seen = await WhenCount(fixture.Primary, key, 10);
            seen.Select(o => o.Sequence).ShouldBe(Enumerable.Range(1, 10));
        }
    }

    [Fact]
    public async Task Nothing_is_streamed_when_the_transaction_does_not_commit()
    {
        var key = Guid.NewGuid();

        await using (var scope = fixture.Primary.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IMessageOutbox>().Stream(new CounterIncremented(key, 1), key.ToString());
        }

        await Task.Delay(1500, Ct);
        (await StreamingFixture.Observations(fixture.Primary, key)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_failing_event_is_retried_and_its_offset_is_only_committed_after_success()
    {
        var key = Guid.NewGuid();
        var committedBefore = await fixture.CommittedOffsets(StreamingFixture.PrimaryGroup, "test-flaky");

        // Fails on every attempt until released by the test, so the "still failing" window is deterministic.
        await Stream(fixture.Primary, (new FlakyTracked(key, FailTimes: int.MaxValue), key));

        await StreamingFixture.Eventually(
            () => Task.FromResult(FlakyHandler.Attempts.TryGetValue(key, out var n) && n >= 2 ? "retrying" : null),
            "the event has failed and is being retried");

        // While it keeps failing, the group's committed offset must not move past it.
        (await fixture.CommittedOffsets(StreamingFixture.PrimaryGroup, "test-flaky")).ShouldBe(committedBefore);

        FlakyHandler.Released[key] = true;
        await StreamingFixture.Eventually(
            async () => await fixture.CommittedOffsets(StreamingFixture.PrimaryGroup, "test-flaky") > committedBefore ? "committed" : null,
            "the offset is committed after the successful attempt");

        // Only the successful attempt's write survives, and it came after at least two failed attempts. (Don't compare
        // with FlakyHandler.Attempts: the replay test starts another consumer group whose handler shares that static
        // counter and replays this topic too.)
        var rows = await StreamingFixture.Observations(fixture.Primary, key);
        rows.ShouldHaveSingleItem().Sequence.ShouldBeGreaterThanOrEqualTo(3);
    }

    [Fact]
    public async Task A_poison_event_is_dead_lettered_and_does_not_block_its_partition()
    {
        var key = Guid.NewGuid();

        await Stream(fixture.Primary, (new PoisonTracked(key, Poison: true), key), (new PoisonTracked(key, Poison: false), key));

        // The healthy event behind the poison one (same key, same partition) still gets processed.
        await WhenCount(fixture.Primary, key, 1);

        var dead = await StreamingFixture.Eventually(
            () => Task.FromResult(fixture.ReadAll("test-poison.dlt", TimeSpan.FromSeconds(2)).FirstOrDefault(r => r.Message.Key == key.ToString())),
            "the poison event reaches the dead-letter topic");
        Encoding.UTF8.GetString(dead.Message.Headers.GetLastBytes("x-exception")).ShouldContain("Poison pill");
        Encoding.UTF8.GetString(dead.Message.Headers.GetLastBytes("x-consumer-group")).ShouldBe(StreamingFixture.PrimaryGroup);
    }

    [Fact]
    public async Task A_new_consumer_group_replays_the_stream_and_rebuilds_the_same_projection()
    {
        var key = Guid.NewGuid();
        for (var sequence = 1; sequence <= 5; sequence++)
        {
            await Stream(fixture.Primary, (new CounterIncremented(key, sequence), key));
        }

        var original = await WhenCount(fixture.Primary, key, 5);

        // A brand-new service instance (own group, own empty database) starts from the earliest offset.
        var replica = await fixture.StartHost($"tests-replay-{Guid.NewGuid():N}"[..24]);
        var rebuilt = await WhenCount(replica, key, 5);

        rebuilt.Select(o => o.Sequence).ShouldBe(original.Select(o => o.Sequence));
    }
}

public sealed class StreamEnvelopeTests
{
    [Fact]
    public void Round_trips_metadata_and_payload()
    {
        var envelope = StreamEnvelope.Create(
            Guid.NewGuid(), "tests.counter-incremented.v1", DateTimeOffset.UnixEpoch, Guid.NewGuid(), Guid.NewGuid(), "00-trace-01",
            """{"orderId":"0193a6f0-0000-7000-8000-000000000001","sequence":7}""");

        var read = StreamEnvelope.Parse(envelope.ToBytes());

        (read.MessageId, read.Type, read.OccurredAt, read.CorrelationId, read.CausationId, read.TraceParent)
            .ShouldBe((envelope.MessageId, envelope.Type, envelope.OccurredAt, envelope.CorrelationId, envelope.CausationId, envelope.TraceParent));
        read.Payload.GetProperty("sequence").GetInt32().ShouldBe(7);
    }

    [Fact]
    public void Ignores_fields_it_does_not_know_so_producers_can_add_metadata()
    {
        var json = """{"messageId":"0193a6f0-0000-7000-8000-000000000001","type":"x.y.v1","occurredAt":"2026-11-07T00:00:00+00:00","schemaHint":"new","payload":{}}""";

        var read = StreamEnvelope.Parse(Encoding.UTF8.GetBytes(json));

        read.Type.ShouldBe("x.y.v1");
        read.CorrelationId.ShouldBeNull();
    }
}
