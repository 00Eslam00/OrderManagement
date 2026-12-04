using System.Collections.Concurrent;
using BuildingBlocks.Application.Events;
using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Contracts;
using BuildingBlocks.Persistence;
using BuildingBlocks.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace BuildingBlocks.Streaming.IntegrationTests;

[Message("tests.counter-incremented", MessageKind.Event, Topic = "test-counters")]
public sealed record CounterIncremented(Guid OrderId, int Sequence);

/// <summary>Fails <see cref="FailTimes"/> times before succeeding.</summary>
[Message("tests.flaky-tracked", MessageKind.Event, Topic = "test-flaky")]
public sealed record FlakyTracked(Guid OrderId, int FailTimes);

[Message("tests.poison-tracked", MessageKind.Event, Topic = "test-poison")]
public sealed record PoisonTracked(Guid OrderId, bool Poison);

/// <summary>Fails until its order is released, like an event waiting for a bug fix (see <see cref="ReplayTests"/>).</summary>
[Message("tests.replay-tracked", MessageKind.Event, Topic = "test-replay")]
public sealed record ReplayTracked(Guid OrderId);

/// <summary>Blocks in the consumer group the test chooses (see <see cref="SlowStreamHandler"/>).</summary>
[Message("tests.slow-tracked", MessageKind.Event, Topic = "test-slow")]
public sealed record SlowTracked(Guid OrderId);

/// <summary>A projection row: the order in which this consumer saw each event.</summary>
public sealed class Observation
{
    public long Id { get; set; }

    public Guid OrderId { get; set; }

    public int Sequence { get; set; }

    public string Source { get; set; } = string.Empty;
}

public sealed class StreamDbContext(DbContextOptions<StreamDbContext> options, IDomainEventDispatcher dispatcher)
    : ServiceDbContext(options, dispatcher)
{
    public DbSet<Observation> Observations => Set<Observation>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("streams");
        modelBuilder.Entity<Observation>().ToTable("Observations");
        modelBuilder.AddMessagingTables();
    }
}

public sealed class CounterProjection(StreamDbContext db) : IIntegrationMessageHandler<CounterIncremented>
{
    public Task Handle(CounterIncremented message, MessageContext context, CancellationToken cancellationToken)
    {
        db.Observations.Add(new Observation { OrderId = message.OrderId, Sequence = message.Sequence, Source = "counter" });
        return Task.CompletedTask;
    }
}

public sealed class FlakyHandler(StreamDbContext db)
    : IIntegrationMessageHandler<FlakyTracked>, IIntegrationMessageHandler<PoisonTracked>, IIntegrationMessageHandler<ReplayTracked>
{
    public static readonly ConcurrentDictionary<Guid, int> Attempts = new();

    /// <summary>Orders whose events may now succeed; until released they fail on every attempt.</summary>
    public static readonly ConcurrentDictionary<Guid, bool> Released = new();

    public Task Handle(FlakyTracked message, MessageContext context, CancellationToken cancellationToken)
    {
        var attempt = Attempts.AddOrUpdate(message.OrderId, 1, (_, n) => n + 1);
        db.Observations.Add(new Observation { OrderId = message.OrderId, Sequence = attempt, Source = "flaky" });

        return attempt <= message.FailTimes && !Released.ContainsKey(message.OrderId)
            ? throw new InvalidOperationException($"Simulated failure {attempt}")
            : Task.CompletedTask;
    }

    public Task Handle(ReplayTracked message, MessageContext context, CancellationToken cancellationToken)
    {
        if (!Released.ContainsKey(message.OrderId))
        {
            throw new InvalidOperationException("Not fixed yet");
        }

        db.Observations.Add(new Observation { OrderId = message.OrderId, Sequence = 1, Source = "replay" });
        return Task.CompletedTask;
    }

    public Task Handle(PoisonTracked message, MessageContext context, CancellationToken cancellationToken)
    {
        if (message.Poison)
        {
            throw new InvalidOperationException("Poison pill");
        }

        db.Observations.Add(new Observation { OrderId = message.OrderId, Sequence = 1, Source = "poison" });
        return Task.CompletedTask;
    }
}

/// <summary>
/// In the group named by <see cref="BlockingGroup"/> it signals that it started, then waits for the test to release
/// it (honouring cancellation). Every other group records the event at once, so shared consumers never stall.
/// </summary>
public sealed class SlowStreamHandler(StreamDbContext db, Microsoft.Extensions.Options.IOptions<KafkaOptions> options) : IIntegrationMessageHandler<SlowTracked>
{
    public static string? BlockingGroup { get; set; }

    public static TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task Handle(SlowTracked message, MessageContext context, CancellationToken cancellationToken)
    {
        if (options.Value.ServiceName == BlockingGroup)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
        }

        db.Observations.Add(new Observation { OrderId = message.OrderId, Sequence = 1, Source = "slow" });
    }
}
