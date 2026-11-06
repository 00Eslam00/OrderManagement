using BuildingBlocks.Domain;

namespace BuildingBlocks.Domain.Tests;

public sealed class AggregateRootTests
{
    private sealed record OrderRenamed(Guid OrderId, string Name) : DomainEvent;

    private sealed class Order(Guid id) : AggregateRoot<Guid>(id)
    {
        public void Rename(string name) => Raise(new OrderRenamed(Id, name));
    }

    [Fact]
    public void New_aggregate_has_no_domain_events()
    {
        new Order(Guid.NewGuid()).DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Raised_domain_events_are_collected_in_order()
    {
        var order = new Order(Guid.NewGuid());

        order.Rename("first");
        order.Rename("second");

        order.DomainEvents.Cast<OrderRenamed>().Select(e => e.Name).ShouldBe(["first", "second"]);
    }

    [Fact]
    public void Clearing_domain_events_empties_the_collection()
    {
        var order = new Order(Guid.NewGuid());
        order.Rename("x");

        order.ClearDomainEvents();

        order.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Domain_event_gets_a_unique_id_and_utc_timestamp()
    {
        var before = DateTimeOffset.UtcNow;

        var a = new OrderRenamed(Guid.NewGuid(), "a");
        var b = new OrderRenamed(Guid.NewGuid(), "b");

        a.EventId.ShouldNotBe(b.EventId);
        a.OccurredAt.ShouldBeGreaterThanOrEqualTo(before);
        a.OccurredAt.Offset.ShouldBe(TimeSpan.Zero);
    }
}
