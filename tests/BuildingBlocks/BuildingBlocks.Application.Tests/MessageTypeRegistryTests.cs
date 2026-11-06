using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Contracts;

namespace BuildingBlocks.Application.Tests;

[Message("widgets.make-widget", MessageKind.Command)]
public sealed record MakeWidget(string Name);

[Message("widgets.widget-made", MessageKind.Event, Version = 2)]
public sealed record WidgetMade(string Name);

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
