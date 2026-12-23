using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Deploy.Tests.Repo;

namespace Deploy.Tests;

/// <summary>
/// What on-call relies on (ADR-0018): every alert leads to a runbook section, Prometheus loads the
/// rules, and every image the release pipeline ships is one compose builds.
/// </summary>
public sealed partial class OperationsTests
{
    private static List<JsonObject> Alerts() =>
        Yaml("deploy", "observability", "alerts.yml")["groups"]!.AsArray()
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
    public void Prometheus_loads_the_alert_rules()
    {
        Read("deploy", "observability", "prometheus.yml").ShouldContain("/etc/prometheus/alerts.yml");
        Read("deploy", "docker-compose", "docker-compose.infra.yml")
            .ShouldContain("../observability/alerts.yml:/etc/prometheus/alerts.yml");
    }

    [Fact]
    public void Ci_and_the_release_pipeline_build_every_image_compose_builds()
    {
        var compose = Yaml("deploy", "docker-compose", "docker-compose.yml")["services"]!.AsObject();
        var built = compose.Where(s => s.Value!["build"] is not null).Select(s => s.Key).Order().ToList();

        built.ShouldContain("web");
        foreach (var workflow in new[] { "ci.yml", "delivery.yml" })
        {
            var yaml = Read(".github", "workflows", workflow);
            MatrixImage().Matches(yaml).Select(m => m.Groups[1].Value).Order().ToList().ShouldBe(built, workflow);
        }
    }

    /// <summary>GitHub's anchors: lower case, punctuation dropped, spaces to hyphens.</summary>
    private static HashSet<string> RunbookAnchors() =>
        File.ReadAllLines(PathOf("docs", "runbook.md"))
            .Where(line => line.StartsWith('#'))
            .Select(line => Punctuation().Replace(line.TrimStart('#').Trim().ToLowerInvariant(), string.Empty).Replace(' ', '-'))
            .ToHashSet();

    [GeneratedRegex(@"-\s*\{\s*name:\s*([\w-]+)\s*,\s*(?:project|dockerfile):")]
    private static partial Regex MatrixImage();

    [GeneratedRegex(@"[^\w\- ]")]
    private static partial Regex Punctuation();
}
