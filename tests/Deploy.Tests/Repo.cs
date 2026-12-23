using System.Text.Json.Nodes;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace Deploy.Tests;

/// <summary>Files of the repository, and YAML (compose, workflows, Prometheus rules) as JSON nodes to navigate.</summary>
internal static class Repo
{
    public static string Root { get; } = FindRoot();

    public static string PathOf(params string[] parts) => System.IO.Path.Combine([Root, .. parts]);

    public static string Read(params string[] parts) => File.ReadAllText(PathOf(parts));

    /// <summary>Parses YAML with merge keys (<c>&lt;&lt;: *anchor</c>) resolved, as compose does.</summary>
    public static JsonObject Yaml(params string[] parts)
    {
        var value = new DeserializerBuilder().Build().Deserialize<object>(new MergingParser(new Parser(new StringReader(Read(parts)))));
        return JsonNode.Parse(new SerializerBuilder().JsonCompatible().Build().Serialize(value!))!.AsObject();
    }

    /// <summary>Scalars come back from YAML as strings; compare them as such.</summary>
    public static string Str(JsonNode? node) => node switch
    {
        null => string.Empty,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        _ => node.ToJsonString(),
    };

    public static IEnumerable<JsonObject> Items(JsonNode? array) => array?.AsArray().OfType<JsonObject>() ?? [];

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "OrderManagement.sln")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Could not find the repository root (OrderManagement.sln).");
    }
}
