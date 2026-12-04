using System.Text;
using Microsoft.Extensions.DependencyInjection;
using BuildingBlocks.Application.Messaging.Integration;

namespace BuildingBlocks.Streaming.IntegrationTests;

/// <summary>
/// Dead-letter topic replay (ADR-0018): once the cause is fixed, dead-lettered events go back onto their topic. Every
/// group reads them again; those that already handled them drop them in the inbox.
/// </summary>
/// <remarks>Runs alone, so no other test's consumer group is half-way through dead-lettering the same event.</remarks>
[Collection(nameof(ReplayTests))]
public sealed class ReplayTests(StreamingFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Replayed_events_are_handled_once_the_cause_is_fixed_and_only_replayed_once()
    {
        var key = Guid.NewGuid();
        await using (var scope = fixture.Primary.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IMessageOutbox>().Stream(new ReplayTracked(key), key.ToString(), correlationId: key);
            await scope.ServiceProvider.GetRequiredService<StreamDbContext>().SaveChangesAsync(Ct);
        }

        // Every group that has seen the event dead-letters it after its retries; wait until they all have.
        var deadLettered = await DeadLettersSettled(key);

        FlakyHandler.Released[key] = true; // the "fix"
        var replayed = await DeadLetterTopicReplay.ReplayAsync(fixture.BootstrapServers, "test-replay", Ct);

        replayed.ShouldBe(deadLettered);
        var handled = await StreamingFixture.Eventually(
            async () => (await StreamingFixture.Observations(fixture.Primary, key)) is { Count: > 0 } seen ? seen : null,
            "the replayed event is handled");
        handled.Count.ShouldBe(1);

        var copies = fixture.ReadAll("test-replay", TimeSpan.FromSeconds(2)).Where(r => r.Message.Key == key.ToString()).ToList();
        copies.Count.ShouldBe(1 + deadLettered, "the original plus one copy per dead letter");
        var copy = copies[^1].Message.Headers;
        copy.TryGetLastBytes("x-exception", out _).ShouldBeFalse("dead-letter details stay on the dead-letter topic");
        Encoding.UTF8.GetString(copy.GetLastBytes("x-replayed-from")).ShouldStartWith("test-replay [");

        // The replay group remembers where it stopped.
        (await DeadLetterTopicReplay.ReplayAsync(fixture.BootstrapServers, "test-replay", Ct)).ShouldBe(0);
    }

    private async Task<int> DeadLettersSettled(Guid key)
    {
        var previous = -1;
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            var count = TryReadAll("test-replay.dlt").Count(r => r.Message.Key == key.ToString());
            if (count > 0 && count == previous)
            {
                return count;
            }

            previous = count;
            await Task.Delay(1500, Ct);
        }

        throw new TimeoutException("The event was not dead-lettered.");
    }

    private List<Confluent.Kafka.ConsumeResult<string, byte[]>> TryReadAll(string topic)
    {
        try
        {
            return fixture.ReadAll(topic, TimeSpan.FromSeconds(2));
        }
        catch (Confluent.Kafka.ConsumeException)
        {
            return []; // not created yet: nothing dead-lettered so far
        }
    }

    [Fact]
    public async Task Replaying_a_topic_that_never_dead_lettered_anything_does_nothing()
    {
        (await DeadLetterTopicReplay.ReplayAsync(fixture.BootstrapServers, $"never-{Guid.NewGuid():N}", Ct)).ShouldBe(0);
    }
}

[CollectionDefinition(nameof(ReplayTests), DisableParallelization = true)]
public sealed class ReplayRunsAlone;
