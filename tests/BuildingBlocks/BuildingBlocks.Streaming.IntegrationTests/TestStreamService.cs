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

public sealed class FlakyHandler(StreamDbContext db) : IIntegrationMessageHandler<FlakyTracked>, IIntegrationMessageHandler<PoisonTracked>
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
