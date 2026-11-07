using System.Reflection;
using BuildingBlocks.Contracts;

namespace BuildingBlocks.Application.Messaging.Integration;

/// <param name="Topic">The Kafka topic for stream events; null for messages that travel over RabbitMQ.</param>
public sealed record MessageDescriptor(Type Type, string Name, MessageKind Kind, string? Topic = null)
{
    public bool IsStream => Topic is not null;
}

/// <summary>Maps message types to their wire names and back. Built once from the contracts assemblies.</summary>
public sealed class MessageTypeRegistry
{
    private readonly Dictionary<Type, MessageDescriptor> _byType;
    private readonly Dictionary<string, MessageDescriptor> _byName;

    /// <summary>Registers every public type marked with <see cref="MessageAttribute"/>.</summary>
    public MessageTypeRegistry(IEnumerable<Assembly> contractAssemblies)
        : this(contractAssemblies?.Distinct().SelectMany(a => a.GetExportedTypes()) ?? throw new ArgumentNullException(nameof(contractAssemblies)))
    {
    }

    private MessageTypeRegistry(IEnumerable<Type> types)
    {
        var descriptors = types
            .Select(t => (Type: t, Attribute: t.GetCustomAttribute<MessageAttribute>()))
            .Where(x => x.Attribute is not null)
            .Select(x => new MessageDescriptor(x.Type, x.Attribute!.FullName, x.Attribute.Kind, x.Attribute.Topic))
            .ToList();

        var streamedCommand = descriptors.FirstOrDefault(d => d.IsStream && d.Kind != MessageKind.Event);
        if (streamedCommand is not null)
        {
            throw new InvalidOperationException(
                $"{streamedCommand.Type.FullName} has a Topic but is a {streamedCommand.Kind}. Only events can be streamed.");
        }

        var duplicate = descriptors.GroupBy(d => d.Name).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException(
                $"Message name '{duplicate.Key}' is used by {string.Join(", ", duplicate.Select(d => d.Type.FullName))}.");
        }

        _byType = descriptors.ToDictionary(d => d.Type);
        _byName = descriptors.ToDictionary(d => d.Name, StringComparer.Ordinal);
    }

    public IReadOnlyCollection<MessageDescriptor> All => _byType.Values;

    /// <summary>Registers exactly <paramref name="types"/> (for tests and tools).</summary>
    public static MessageTypeRegistry FromTypes(IEnumerable<Type> types) => new(types);

    public MessageDescriptor Describe(Type type) =>
        _byType.TryGetValue(type, out var descriptor)
            ? descriptor
            : throw new InvalidOperationException($"{type.FullName} is not a registered message. Add [Message] to it.");

    public bool TryResolve(string name, out Type type)
    {
        var found = _byName.TryGetValue(name, out var descriptor);
        type = found ? descriptor!.Type : typeof(object);
        return found;
    }
}
