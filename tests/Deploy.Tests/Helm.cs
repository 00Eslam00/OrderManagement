using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using YamlDotNet.Serialization;

namespace Deploy.Tests;

/// <summary>Runs the helm CLI against the charts in deploy/helm and parses what it renders.</summary>
internal static class Helm
{
    private static readonly Lazy<string?> Executable = new(Find);

    public static string RepositoryRoot { get; } = FindRepositoryRoot();

    public static string Chart(string name) => Path.Combine(RepositoryRoot, "deploy", "helm", name);

    /// <summary>Skips the calling test when helm isn't installed (CI installs it).</summary>
    public static void Require()
    {
        if (Executable.Value is null)
        {
            Assert.Skip("helm is not installed (https://helm.sh/docs/intro/install/)");
        }
    }

    /// <summary><c>helm template</c> with the given values files and --set overrides, as parsed manifests.</summary>
    public static Manifests Template(string chart, IEnumerable<string>? valuesFiles = null, params string[] set)
    {
        var args = new List<string> { "template", "oms", Chart(chart), "--namespace", "oms" };
        foreach (var file in valuesFiles ?? [])
        {
            args.AddRange(["-f", Path.Combine(Chart(chart), file)]);
        }

        foreach (var value in set)
        {
            args.AddRange(["--set", value]);
        }

        return Manifests.Parse(Run(args));
    }

    public static string Run(IEnumerable<string> args)
    {
        Require();
        var start = new ProcessStartInfo(Executable.Value!)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"helm {string.Join(' ', args)} failed ({process.ExitCode}):\n{error}");
        }

        return output.Result;
    }

    private static string? Find()
    {
        var name = OperatingSystem.IsWindows() ? "helm.exe" : "helm";
        var candidates = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, name));

        // A winget install only reaches PATH in new shells; look where it puts the binary too.
        var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
        if (OperatingSystem.IsWindows() && Directory.Exists(winget))
        {
            candidates = candidates.Concat(Directory.EnumerateDirectories(winget, "Helm.Helm_*")
                .Select(dir => Path.Combine(dir, "windows-amd64", name)));
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    private static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OrderManagement.sln")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Could not find the repository root (OrderManagement.sln).");
    }
}

/// <summary>Rendered Kubernetes objects as JSON nodes, so tests can navigate them like the API would.</summary>
internal sealed class Manifests(IReadOnlyList<JsonObject> objects)
{
    public IReadOnlyList<JsonObject> All => objects;

    public static Manifests Parse(string yaml)
    {
        var reader = new DeserializerBuilder().Build();
        var toJson = new SerializerBuilder().JsonCompatible().Build();
        var parsed = new List<JsonObject>();
        foreach (var document in yaml.Split("\n---", StringSplitOptions.RemoveEmptyEntries))
        {
            var value = reader.Deserialize<object>(document);
            if (value is not null && JsonNode.Parse(toJson.Serialize(value)) is JsonObject manifest)
            {
                parsed.Add(manifest);
            }
        }

        return new Manifests(parsed);
    }

    public IEnumerable<JsonObject> OfKind(string kind) => objects.Where(o => Str(o["kind"]) == kind);

    public JsonObject Single(string kind, string name) =>
        OfKind(kind).SingleOrDefault(o => Name(o) == name)
        ?? throw new InvalidOperationException($"No {kind} named '{name}' was rendered.");

    public bool Has(string kind, string name) => OfKind(kind).Any(o => Name(o) == name);

    public static string Name(JsonNode o) => Str(o["metadata"]?["name"]);

    /// <summary>Scalars come back from YAML as strings; compare them as such.</summary>
    public static string Str(JsonNode? node) => node switch
    {
        null => string.Empty,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        _ => node.ToJsonString(),
    };

    public static IEnumerable<JsonObject> Items(JsonNode? array) => array?.AsArray().OfType<JsonObject>() ?? [];

    public static JsonObject PodSpec(JsonObject workload) => workload["spec"]!["template"]!["spec"]!.AsObject();

    public static IEnumerable<JsonObject> Containers(JsonObject workload) =>
        Items(PodSpec(workload)["containers"]).Concat(Items(PodSpec(workload)["initContainers"]));

    /// <summary>Env vars of a container: name → the literal value, or "secret:{name}/{key}" for secret references.</summary>
    public static Dictionary<string, string> Env(JsonObject container) =>
        Items(container["env"]).ToDictionary(
            e => Str(e["name"]),
            e => e["valueFrom"]?["secretKeyRef"] is { } secret
                ? $"secret:{Str(secret["name"])}/{Str(secret["key"])}"
                : Str(e["value"]));

    public override string ToString() => JsonSerializer.Serialize(objects.Select(o => $"{Str(o["kind"])}/{Name(o)}"));
}
