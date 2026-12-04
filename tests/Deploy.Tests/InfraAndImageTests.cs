using static Deploy.Tests.Manifests;

namespace Deploy.Tests;

/// <summary>The dev infrastructure chart, and the container images' build recipes.</summary>
public sealed class InfraAndImageTests
{
    private static string Repo(params string[] parts) => Path.Combine([Helm.RepositoryRoot, .. parts]);

    [Fact]
    public void The_infra_chart_lints_cleanly()
    {
        Helm.Run(["lint", Helm.Chart("oms-infra"), "--strict"]);
    }

    [Fact]
    public void It_creates_the_secrets_and_service_names_the_app_chart_expects()
    {
        var rendered = Helm.Template("oms-infra");

        rendered.Has("Secret", "oms-infra-sqlserver").ShouldBeTrue();
        rendered.Has("Secret", "oms-infra-rabbitmq").ShouldBeTrue();
        foreach (var service in new[] { "sqlserver", "rabbitmq", "kafka", "redis", "otel-collector" })
        {
            rendered.Has("Service", service).ShouldBeTrue(service);
        }
    }

    [Fact]
    public void Kafka_advertises_the_in_cluster_address()
    {
        var kafka = Items(PodSpec(Helm.Template("oms-infra").Single("StatefulSet", "kafka"))["containers"]).Single();

        Env(kafka)["KAFKA_ADVERTISED_LISTENERS"].ShouldBe("PLAINTEXT://kafka:9092");
    }

    [Fact]
    public void Compose_and_kubernetes_run_the_same_observability_configuration()
    {
        var rendered = Helm.Template("oms-infra");
        var collectorFile = File.ReadAllText(Repo("deploy", "helm", "oms-infra", "files", "observability", "otel-collector.yaml"));

        Str(rendered.Single("ConfigMap", "otel-collector")["data"]!["config.yaml"]).TrimEnd().ShouldBe(collectorFile.ReplaceLineEndings("\n").TrimEnd());

        var compose = File.ReadAllText(Repo("deploy", "docker-compose", "docker-compose.infra.yml"));
        compose.ShouldContain("../helm/oms-infra/files/observability/otel-collector.yaml");
        compose.ShouldContain("../helm/oms-infra/files/observability/grafana/dashboards");
    }

    [Fact]
    public void Observability_can_be_left_out()
    {
        Helm.Template("oms-infra", set: ["observability.enabled=false"]).Has("Service", "jaeger").ShouldBeFalse();
    }

    [Fact]
    public void Service_images_are_chiseled_and_run_as_the_non_root_app_user()
    {
        var dockerfile = File.ReadAllText(Repo("deploy", "docker", "service.Dockerfile"));
        var runtime = dockerfile[dockerfile.LastIndexOf("FROM ", StringComparison.Ordinal)..];

        runtime.ShouldContain("-noble-chiseled-extra");
        runtime.ShouldContain("USER $APP_UID");
        runtime.ShouldContain("--chown=0:0", customMessage: "binaries are not writable by the app user");
    }

    [Fact]
    public void The_ui_image_runs_unprivileged_nginx()
    {
        var dockerfile = File.ReadAllText(Repo("deploy", "docker", "web.Dockerfile"));

        dockerfile.ShouldContain("FROM nginxinc/nginx-unprivileged:");
        dockerfile.ShouldContain("USER 101");
    }

    [Fact]
    public void Development_secrets_never_reach_the_build_context()
    {
        var ignored = File.ReadAllLines(Repo(".dockerignore"));

        ignored.ShouldContain("**/appsettings.Development.json");
        ignored.ShouldContain("**/keys/");
        ignored.ShouldContain("**/.env");
    }
}
