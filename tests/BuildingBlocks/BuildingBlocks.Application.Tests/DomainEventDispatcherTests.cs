using BuildingBlocks.Application.Events;
using BuildingBlocks.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Application.Tests;

public sealed class DomainEventDispatcherTests
{
    public sealed record WidgetCreated(string Name) : DomainEvent;

    public sealed record WidgetDeleted(string Name) : DomainEvent;

    public sealed class Journal
    {
        public List<string> Entries { get; } = [];
    }

    public sealed class AuditWidgetCreated(Journal journal) : IDomainEventHandler<WidgetCreated>
    {
        public Task Handle(WidgetCreated domainEvent, CancellationToken cancellationToken)
        {
            journal.Entries.Add($"audit:{domainEvent.Name}");
            return Task.CompletedTask;
        }
    }

    public sealed class ProjectWidgetCreated(Journal journal) : IDomainEventHandler<WidgetCreated>
    {
        public Task Handle(WidgetCreated domainEvent, CancellationToken cancellationToken)
        {
            journal.Entries.Add($"project:{domainEvent.Name}");
            return Task.CompletedTask;
        }
    }

    private static (IDomainEventDispatcher Dispatcher, Journal Journal) Build()
    {
        var journal = new Journal();
        var provider = new ServiceCollection()
            .AddLogging()
            .AddSingleton(journal)
            .AddCqrs(typeof(DomainEventDispatcherTests).Assembly)
            .BuildServiceProvider();

        return (provider.GetRequiredService<IDomainEventDispatcher>(), journal);
    }

    [Fact]
    public async Task Dispatches_each_event_to_every_registered_handler_for_its_type()
    {
        var (dispatcher, journal) = Build();

        await dispatcher.DispatchAsync([new WidgetCreated("a"), new WidgetCreated("b")], TestContext.Current.CancellationToken);

        journal.Entries.ShouldBe(["audit:a", "project:a", "audit:b", "project:b"], ignoreOrder: true);
        journal.Entries.IndexOf("audit:a").ShouldBeLessThan(journal.Entries.IndexOf("audit:b"));
    }

    [Fact]
    public async Task Events_without_handlers_are_ignored()
    {
        var (dispatcher, journal) = Build();

        await dispatcher.DispatchAsync([new WidgetDeleted("x")], TestContext.Current.CancellationToken);

        journal.Entries.ShouldBeEmpty();
    }
}
