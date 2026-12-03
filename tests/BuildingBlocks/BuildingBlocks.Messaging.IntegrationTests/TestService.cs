using System.Collections.Concurrent;
using BuildingBlocks.Application.Events;
using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Contracts;
using BuildingBlocks.Persistence;
using BuildingBlocks.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace BuildingBlocks.Messaging.IntegrationTests;

// A tiny "service" used to exercise the messaging building blocks end to end.

[Message("tests.ping", MessageKind.Command)]
public sealed record Ping(Guid OrderId, string Text);

[Message("tests.pong", MessageKind.Event)]
public sealed record Pong(Guid OrderId, string Text);

[Message("tests.widget-tracked", MessageKind.Event, Topic = "test-stream")]
public sealed record WidgetTracked(Guid OrderId, int Sequence);

/// <summary>Fails <see cref="FailTimes"/> times before succeeding.</summary>
[Message("tests.flaky", MessageKind.Command)]
public sealed record Flaky(Guid OrderId, int FailTimes);

/// <summary>Handled only when released by the test (see <see cref="SlowHandler"/>).</summary>
[Message("tests.slow", MessageKind.Command)]
public sealed record Slow(Guid OrderId);

public sealed class Widget
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrderId { get; set; }

    public string Note { get; set; } = string.Empty;
}

public sealed class TestDbContext(DbContextOptions<TestDbContext> options, IDomainEventDispatcher dispatcher)
    : ServiceDbContext(options, dispatcher)
{
    public DbSet<Widget> Widgets => Set<Widget>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("tests");
        modelBuilder.Entity<Widget>().ToTable("Widgets");
        modelBuilder.AddMessagingTables();
    }
}

public sealed class PingHandler(TestDbContext db, IMessageOutbox outbox) : IIntegrationMessageHandler<Ping>
{
    public Task Handle(Ping message, MessageContext context, CancellationToken cancellationToken)
    {
        db.Widgets.Add(new Widget { OrderId = message.OrderId, Note = message.Text });
        outbox.Publish(new Pong(message.OrderId, message.Text.ToUpperInvariant()));
        return Task.CompletedTask;
    }
}

public sealed class FlakyHandler(TestDbContext db) : IIntegrationMessageHandler<Flaky>
{
    public static readonly ConcurrentDictionary<Guid, int> Attempts = new();

    public Task Handle(Flaky message, MessageContext context, CancellationToken cancellationToken)
    {
        var attempt = Attempts.AddOrUpdate(message.OrderId, 1, (_, n) => n + 1);

        // Written on every attempt; only the successful attempt's row may survive.
        db.Widgets.Add(new Widget { OrderId = message.OrderId, Note = $"attempt {attempt}" });

        return attempt <= message.FailTimes
            ? throw new InvalidOperationException($"Simulated failure {attempt}")
            : Task.CompletedTask;
    }
}

/// <summary>Signals when it starts, then waits for the test to release it (honouring cancellation).</summary>
public sealed class SlowHandler(TestDbContext db) : IIntegrationMessageHandler<Slow>
{
    private static readonly ConcurrentDictionary<Guid, TaskCompletionSource> StartedGates = new();
    private static readonly ConcurrentDictionary<Guid, TaskCompletionSource> ReleaseGates = new();

    public static Task Started(Guid orderId) => Gate(StartedGates, orderId).Task;

    public static void Release(Guid orderId) => Gate(ReleaseGates, orderId).TrySetResult();

    public async Task Handle(Slow message, MessageContext context, CancellationToken cancellationToken)
    {
        Gate(StartedGates, message.OrderId).TrySetResult();
        await Gate(ReleaseGates, message.OrderId).Task.WaitAsync(cancellationToken);
        db.Widgets.Add(new Widget { OrderId = message.OrderId, Note = "slow" });
    }

    private static TaskCompletionSource Gate(ConcurrentDictionary<Guid, TaskCompletionSource> gates, Guid orderId) =>
        gates.GetOrAdd(orderId, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
}
