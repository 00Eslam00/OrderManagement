using System.Text.Json.Nodes;
using static Deploy.Tests.Repo;

namespace Deploy.Tests;

/// <summary>The compose stack (deploy/docker-compose): the one way the whole system runs, locally and in CI.</summary>
public sealed class ComposeTests
{
    private static JsonObject System => Yaml("deploy", "docker-compose", "docker-compose.yml")["services"]!.AsObject();

    private static JsonObject Infra => Yaml("deploy", "docker-compose", "docker-compose.infra.yml")["services"]!.AsObject();

    private static List<string> Volumes(JsonObject services, string service) =>
        services[service]!["volumes"]!.AsArray().Select(v => Str(v)).ToList();

    [Fact]
    public void The_system_includes_the_infrastructure_stack()
    {
        Yaml("deploy", "docker-compose", "docker-compose.yml")["include"]!.AsArray().Select(i => Str(i)).ShouldContain("docker-compose.infra.yml");
    }

    [Fact]
    public void Observability_backends_run_the_configs_in_deploy_observability()
    {
        Volumes(Infra, "otel-collector").ShouldContain("../observability/otel-collector.yaml:/etc/otelcol/config.yaml:ro");
        Volumes(Infra, "prometheus").ShouldContain("../observability/prometheus.yml:/etc/prometheus/prometheus.yml:ro");
        Volumes(Infra, "grafana").ShouldContain("../observability/grafana/dashboards:/var/lib/grafana/dashboards:ro");

        var bindMounts = Volumes(Infra, "otel-collector").Concat(Volumes(Infra, "prometheus")).Concat(Volumes(Infra, "grafana"))
            .Where(m => m.StartsWith("../", StringComparison.Ordinal)); // not the named data volumes
        foreach (var mount in bindMounts)
        {
            var source = mount.Split(':')[0];
            Path.Exists(Path.GetFullPath(Path.Combine(PathOf("deploy", "docker-compose"), source))).ShouldBeTrue(mount);
        }
    }

    [Fact]
    public void Every_dotnet_service_is_built_from_the_shared_recipe_and_its_project_exists()
    {
        var built = System.Where(s => s.Value!["build"]?["args"]?["PROJECT"] is not null).ToList();

        built.Count.ShouldBe(9, "seven services, the gateway and the ops tool");
        foreach (var (name, service) in built)
        {
            Str(service!["build"]!["dockerfile"]).ShouldBe("deploy/docker/service.Dockerfile", name);
            Directory.Exists(PathOf(Str(service["build"]!["args"]!["PROJECT"]).Split('/'))).ShouldBeTrue(name);
            Str(service["image"]).ShouldBe($"oms/{name}:dev");
        }
    }

    [Fact]
    public void The_gateway_routes_every_cluster_in_its_appsettings_to_the_compose_service()
    {
        // Guards against drift: a route added to appsettings.json without a destination here would 404 in compose.
        var appsettings = JsonNode.Parse(Read("src", "Gateway", "Gateway.Api", "appsettings.json"))!;
        var clusters = appsettings["ReverseProxy"]!["Clusters"]!.AsObject().Select(c => c.Key).ToList();
        var env = System["gateway"]!["environment"]!.AsObject();

        clusters.ShouldNotBeEmpty();
        foreach (var cluster in clusters)
        {
            Str(env[$"ReverseProxy__Clusters__{cluster}__Destinations__primary__Address"]).ShouldBe($"http://{cluster}:8080/");
            System.ContainsKey(cluster).ShouldBeTrue($"no compose service named {cluster}");
        }
    }

    [Fact]
    public void The_gateway_rate_limits_default_to_the_production_values_and_can_be_lifted_for_load_tests()
    {
        var limits = JsonNode.Parse(Read("src", "Gateway", "Gateway.Api", "appsettings.json"))!["Gateway"]!["RateLimits"]!;
        var env = System["gateway"]!["environment"]!.AsObject();

        Str(env["Gateway__RateLimits__PerUser__PermitLimit"]).ShouldBe($"${{GATEWAY_PER_USER_LIMIT:-{limits["PerUser"]!["PermitLimit"]}}}");
        Str(env["Gateway__RateLimits__Auth__PermitLimit"]).ShouldBe($"${{GATEWAY_AUTH_LIMIT:-{limits["Auth"]!["PermitLimit"]}}}");
    }

    [Fact]
    public void The_ops_tool_is_never_started_by_up()
    {
        System["ops"]!["profiles"]!.AsArray().Select(p => Str(p)).ShouldBe(["tools"]);
    }
}
