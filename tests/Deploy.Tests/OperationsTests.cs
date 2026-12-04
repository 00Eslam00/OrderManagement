using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Deploy.Tests.Manifests;

namespace Deploy.Tests;

/// <summary>
/// What on-call relies on (ADR-0018): every alert leads to a runbook section, both environments load the same
/// rules, and every image the release pipeline ships is the one the scripts build.
/// </summary>
public sealed partial class OperationsTests
{
    private static string Repo(params string[] parts) => Path.Combine([Helm.RepositoryRoot, .. parts]);

    private static string AlertsFile => Repo("deploy", "helm", "oms-infra", "files", "observability", "alerts.yml");

    private static List<JsonObject> Alerts() =>
        Parse(File.ReadAllText(AlertsFile)).All.Single()["groups"]!.AsArray()
            .SelectMany(g => Items(g!["rules"]))
            .ToList();

    [Fact]
    public void Every_alert_links_to_a_runbook_section_that_exists()
    {
        var anchors = RunbookAnchors();
        var alerts = Alerts();

        alerts.ShouldNotBeEmpty();
        foreach (var alert in alerts)
        {
            var name = Str(alert["alert"]);
            var url = Str(alert["annotations"]!["runbook_url"]);
            url.ShouldBe($"docs/runbook.md#{name.ToLowerInvariant()}", name);
            anchors.ShouldContain(name.ToLowerInvariant(), $"docs/runbook.md has no section for {name}");
        }
    }

    [Fact]
    public void Every_alert_says_how_urgent_it_is_and_what_is_wrong()
    {
        foreach (var alert in Alerts())
        {
            var name = Str(alert["alert"]);
            Str(alert["labels"]!["severity"]).ShouldBeOneOf(["page", "ticket"], name);
            Str(alert["annotations"]!["summary"]).ShouldNotBeNullOrWhiteSpace(name);
        }
    }

    [Fact]
    public void Prometheus_loads_the_same_alert_rules_in_compose_and_kubernetes()
    {
        var file = File.ReadAllText(AlertsFile).ReplaceLineEndings("\n").TrimEnd();
        var prometheus = Helm.Template("oms-infra").Single("ConfigMap", "prometheus")["data"]!;

        Str(prometheus["alerts.yml"]).TrimEnd().ShouldBe(file);
        Str(prometheus["prometheus.yml"]).ShouldContain("/etc/prometheus/alerts.yml");
        File.ReadAllText(Repo("deploy", "docker-compose", "docker-compose.infra.yml"))
            .ShouldContain("../helm/oms-infra/files/observability/alerts.yml:/etc/prometheus/alerts.yml");
    }

    [Fact]
    public void Ci_and_the_release_pipeline_build_every_image_the_build_script_builds()
    {
        var script = File.ReadAllText(Repo("deploy", "k8s", "build-images.ps1"));
        var scripted = ScriptedImage().Matches(script).Select(m => m.Groups[1].Value).Append("web").Order().ToList();

        foreach (var workflow in new[] { "ci.yml", "delivery.yml" })
        {
            var yaml = File.ReadAllText(Repo(".github", "workflows", workflow));
            MatrixImage().Matches(yaml).Select(m => m.Groups[1].Value).Order().ToList().ShouldBe(scripted, workflow);
        }
    }

    [Fact]
    public void The_ci_cluster_pulls_from_the_registry_and_publishes_nothing_outside_the_cluster()
    {
        // kind has no load balancer: helm --wait would hang on a LoadBalancer Service.
        var rendered = Helm.Template("oms", ["values-ci.yaml"], "image.registry=ghcr.io", "image.repository=acme/oms", "image.tag=abc123");

        rendered.OfKind("Service").ShouldAllBe(s => Str(s["spec"]!["type"]) != "LoadBalancer");
        Str(AppContainer(rendered.Single("Deployment", "ordering"))["image"]).ShouldBe("ghcr.io/acme/oms/ordering:abc123");
    }

    [Fact]
    public void Staging_pulls_with_a_secret_and_keeps_production_defaults()
    {
        var rendered = Helm.Template("oms", ["values-staging.yaml"], "image.registry=ghcr.io", "image.repository=acme/oms", "image.tag=abc123");
        var pod = PodSpec(rendered.Single("Deployment", "ordering"));

        Items(pod["imagePullSecrets"]).Select(s => Str(s["name"])).ShouldBe(["ghcr"]);
        Env(AppContainer(rendered.Single("Deployment", "ordering")))["ASPNETCORE_ENVIRONMENT"].ShouldBe("Production");
        var identityMigration = Items(PodSpec(rendered.Single("Deployment", "identity"))["initContainers"]).Single();
        Env(identityMigration).ShouldNotContainKey("Identity__SeedAdmin__Password", "no dev credentials on staging");
    }

    private static JsonObject AppContainer(JsonObject deployment) => Items(PodSpec(deployment)["containers"]).Single();

    /// <summary>GitHub's anchors: lower case, punctuation dropped, spaces to hyphens.</summary>
    private static HashSet<string> RunbookAnchors() =>
        File.ReadAllLines(Repo("docs", "runbook.md"))
            .Where(line => line.StartsWith('#'))
            .Select(line => Punctuation().Replace(line.TrimStart('#').Trim().ToLowerInvariant(), string.Empty).Replace(' ', '-'))
            .ToHashSet();

    [GeneratedRegex(@"^\s+(\w+)\s+=\s+""src/", RegexOptions.Multiline)]
    private static partial Regex ScriptedImage();

    [GeneratedRegex(@"-\s*\{\s*name:\s*([\w-]+)\s*,\s*(?:project|dockerfile):")]
    private static partial Regex MatrixImage();

    [GeneratedRegex(@"[^\w\- ]")]
    private static partial Regex Punctuation();
}
