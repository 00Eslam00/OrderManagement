using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Contracts;

namespace Contracts.Tests;

public sealed partial class ContractConventionTests
{
    private static readonly Assembly ContractsAssembly = typeof(Contracts.Inventory.ReserveStock).Assembly;

    private static readonly MessageTypeRegistry Registry = new([ContractsAssembly]);

    public static TheoryData<Type> MessageTypes() => [.. Registry.All.Select(d => d.Type)];

    [Fact]
    public void Contracts_assembly_defines_messages()
    {
        Registry.All.Count.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void Wire_names_are_unique_and_follow_the_context_dot_kebab_case_dot_version_pattern()
    {
        Registry.All.Select(d => d.Name).ShouldBeUnique();
        Registry.All.ShouldAllBe(d => WireName().IsMatch(d.Name));
    }

    [Theory]
    [MemberData(nameof(MessageTypes))]
    public void Messages_are_sealed_records_identified_by_order(Type type)
    {
        type.IsSealed.ShouldBeTrue();
        type.GetMethod("<Clone>$").ShouldNotBeNull($"{type.Name} should be a record");
        type.GetProperty("OrderId")?.PropertyType.ShouldBe(typeof(Guid), $"{type.Name}.OrderId correlates the saga");
    }

    [Fact]
    public void Stream_topics_are_kebab_case_and_every_stream_event_is_keyed_by_order()
    {
        var streams = Registry.All.Where(d => d.IsStream).ToList();

        streams.Count.ShouldBeGreaterThan(0);
        streams.ShouldAllBe(d => TopicName().IsMatch(d.Topic!));

        // The partition key is the order id, so every event about one order lands on one partition, in order.
        streams.ShouldAllBe(d => d.Type.GetProperty("OrderId") != null);
    }

    [Fact]
    public void Command_names_live_with_the_service_that_handles_them()
    {
        // inventory.* commands go to Inventory, payment.* to Payment, etc. The namespace must match the name prefix.
        foreach (var descriptor in Registry.All)
        {
            var context = descriptor.Name.Split('.')[0];
            descriptor.Type.Namespace.ShouldBe($"Contracts.{char.ToUpperInvariant(context[0])}{context[1..]}");
        }
    }

    /// <summary>
    /// The wire shape of every message. A change here means a consumer somewhere may break: only add optional
    /// members within a version, or publish a new version (ADR-0006).
    /// </summary>
    [Fact]
    public Task Message_schemas_match_the_approved_snapshot()
    {
        var schema = new StringBuilder();
        foreach (var descriptor in Registry.All.OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            schema.AppendLine(CultureInfo.InvariantCulture, $"{descriptor.Name} ({descriptor.Kind}{(descriptor.IsStream ? $" on topic {descriptor.Topic}" : string.Empty)})");
            Describe(descriptor.Type, schema, indent: "  ");
        }

        return Verify(schema.ToString());
    }

    private static void Describe(Type type, StringBuilder schema, string indent)
    {
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.Name != "EqualityContract"))
        {
            schema.AppendLine(CultureInfo.InvariantCulture, $"{indent}{property.Name}: {TypeName(property.PropertyType)}");
            var element = property.PropertyType.IsGenericType ? property.PropertyType.GetGenericArguments()[0] : property.PropertyType;
            if (element.Namespace?.StartsWith("Contracts", StringComparison.Ordinal) == true)
            {
                Describe(element, schema, indent + "  ");
            }
        }
    }

    private static string TypeName(Type type) => type.IsGenericType
        ? $"{type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)]}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>"
        : Nullable.GetUnderlyingType(type) is { } inner ? $"{inner.Name}?" : type.Name;

    [GeneratedRegex(@"^[a-z]+\.[a-z]+(-[a-z]+)*\.v\d+$")]
    private static partial Regex WireName();

    [GeneratedRegex("^[a-z]+(-[a-z]+)*$")]
    private static partial Regex TopicName();
}
