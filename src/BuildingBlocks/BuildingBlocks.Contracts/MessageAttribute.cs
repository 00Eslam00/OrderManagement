namespace BuildingBlocks.Contracts;

public enum MessageKind
{
    /// <summary>An instruction to exactly one service, which owns the handling queue.</summary>
    Command,

    /// <summary>A fact that happened; any number of services may subscribe.</summary>
    Event,
}

/// <summary>
/// Marks a record as an integration message and gives it a stable wire name, independent of the CLR type name.
/// The full name is <c>{Name}.v{Version}</c>, e.g. <c>inventory.reserve-stock.v1</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class MessageAttribute(string name, MessageKind kind) : Attribute
{
    public string Name { get; } = name;

    public MessageKind Kind { get; } = kind;

    public int Version { get; init; } = 1;

    /// <summary>
    /// Set for stream events: the Kafka topic they are appended to, keyed so related events stay in order
    /// (ADR-0012). Unset messages travel over RabbitMQ.
    /// </summary>
    public string? Topic { get; init; }

    public string FullName => $"{Name}.v{Version}";
}
