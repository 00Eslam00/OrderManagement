using System.Reflection;
using BuildingBlocks.Contracts;

namespace BuildingBlocks.Application.Messaging.Integration;

public sealed record MessageDescriptor(Type Type, string Name, MessageKind Kind);

/// <summary>Maps message types to their wire names and back. Built once from the contracts assemblies.</summary>
public sealed class MessageTypeRegistry
{
    private readonly Dictionary<Type, MessageDescriptor> _byType;
    private readonly Dictionary<string, MessageDescriptor> _byName;

    public MessageTypeRegistry(IEnumerable<Assembly> contractAssemblies)
    {
        ArgumentNullException.ThrowIfNull(contractAssemblies);

        var descriptors = contractAssemblies
            .Distinct()
            .SelectMany(a => a.GetTypes())
            .Select(t => (Type: t, Attribute: t.GetCustomAttribute<MessageAttribute>()))
            .Where(x => x.Attribute is not null)
            .Select(x => new MessageDescriptor(x.Type, x.Attribute!.FullName, x.Attribute.Kind))
            .ToList();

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
