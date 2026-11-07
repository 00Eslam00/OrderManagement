using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Contracts;

namespace BuildingBlocks.Application.Tests;

[Message("widgets.make-widget", MessageKind.Command)]
public sealed record MakeWidget(string Name);

[Message("widgets.widget-made", MessageKind.Event, Version = 2)]
public sealed record WidgetMade(string Name);

[Message("widgets.widget-moved", MessageKind.Event, Topic = "widget-events")]
public sealed record WidgetMoved(string Name);

public sealed record NotAMessage(string Name);

public sealed class MessageTypeRegistryTests
{
    private readonly MessageTypeRegistry _registry = new([typeof(MakeWidget).Assembly]);

    [Fact]
    public void Names_messages_by_their_attribute_with_a_version_suffix()
    {
        _registry.Describe(typeof(MakeWidget)).ShouldBe(new MessageDescriptor(typeof(MakeWidget), "widgets.make-widget.v1", MessageKind.Command));
        _registry.Describe(typeof(WidgetMade)).Name.ShouldBe("widgets.widget-made.v2");
    }

    [Fact]
    public void Stream_events_carry_their_kafka_topic_and_broker_messages_do_not()
    {
        var moved = _registry.Describe(typeof(WidgetMoved));
        moved.Topic.ShouldBe("widget-events");
        moved.IsStream.ShouldBeTrue();

        _registry.Describe(typeof(WidgetMade)).Topic.ShouldBeNull();
        _registry.Describe(typeof(WidgetMade)).IsStream.ShouldBeFalse();
    }

    [Fact]
    public void Only_events_can_be_streamed()
    {
        Should.Throw<InvalidOperationException>(() => MessageTypeRegistry.FromTypes([typeof(StreamedCommand)]))
            .Message.ShouldContain("Only events");
    }

    [Fact]
    public void Resolves_wire_names_back_to_types()
    {
        _registry.TryResolve("widgets.widget-made.v2", out var type).ShouldBeTrue();
        type.ShouldBe(typeof(WidgetMade));

        _registry.TryResolve("widgets.unknown.v1", out _).ShouldBeFalse();
    }

    [Fact]
    public void Types_without_the_attribute_are_not_messages()
    {
        Should.Throw<InvalidOperationException>(() => _registry.Describe(typeof(NotAMessage)))
            .Message.ShouldContain(nameof(NotAMessage));
    }

    [Fact]
    public void Lists_every_message_in_the_scanned_assemblies()
    {
        _registry.All.Select(d => d.Type).ShouldContain(typeof(MakeWidget));
        _registry.All.Select(d => d.Type).ShouldContain(typeof(WidgetMade));
        _registry.All.Select(d => d.Type).ShouldNotContain(typeof(NotAMessage));
    }
}

/// <summary>Deliberately invalid, and internal so assembly scans (which see public types only) skip it.</summary>
[Message("widgets.streamed-command", MessageKind.Command, Topic = "widget-events")]
internal sealed record StreamedCommand(string Name);
