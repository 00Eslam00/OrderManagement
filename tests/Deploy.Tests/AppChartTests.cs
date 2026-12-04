using System.Text.Json.Nodes;
using static Deploy.Tests.Manifests;

namespace Deploy.Tests;

/// <summary>
/// The oms chart's guarantees (ADR-0017), checked on what Helm actually renders: hardened pods, the probe and drain
/// contract from ADR-0016, migrations before start, secrets only by reference, and the scaling rules.
/// </summary>
public sealed class AppChartTests
{
    private static readonly string[] DotNetServices = ["identity", "catalog", "inventory", "ordering", "payment", "shipping", "tracking", "gateway"];
    private static readonly string[] WithDatabase = ["identity", "catalog", "inventory", "ordering", "payment", "shipping", "tracking"];

    private static Manifests Render(params string[] set) => Helm.Template("oms", ["values-local.yaml"], set);

    private static JsonObject AppContainer(JsonObject deployment) => Items(PodSpec(deployment)["containers"]).Single();

    [Fact]
    public void The_chart_lints_cleanly()
    {
        Helm.Run(["lint", Helm.Chart("oms"), "-f", Path.Combine(Helm.Chart("oms"), "values-local.yaml"), "--strict"]);
    }

    [Fact]
    public void Every_service_and_the_ui_get_a_deployment_and_a_cluster_service_on_8080()
    {
        var rendered = Render();

        foreach (var name in DotNetServices.Append("web"))
        {
            rendered.Has("Deployment", name).ShouldBeTrue(name);
            Str(Items(rendered.Single("Service", name)["spec"]!["ports"]).Single()["port"]).ShouldBe("8080", name);
        }
    }

    [Fact]
    public void Every_pod_runs_hardened()
    {
        foreach (var deployment in Render().OfKind("Deployment"))
        {
            var name = Name(deployment);
            var pod = PodSpec(deployment);
            Str(pod["securityContext"]!["runAsNonRoot"]).ShouldBe("true", name);
            Str(pod["securityContext"]!["seccompProfile"]!["type"]).ShouldBe("RuntimeDefault", name);
            Str(pod["automountServiceAccountToken"]).ShouldBe("false", name);

            foreach (var container in Containers(deployment))
            {
                var security = container["securityContext"]!;
                Str(security["allowPrivilegeEscalation"]).ShouldBe("false", name);
                Str(security["readOnlyRootFilesystem"]).ShouldBe("true", name);
                Str(security["capabilities"]!["drop"]![0]).ShouldBe("ALL", name);
                Str(container["resources"]!["limits"]!["memory"]).ShouldNotBeEmpty(name);
                Str(container["resources"]!["requests"]!["cpu"]).ShouldNotBeEmpty(name);
                Str(container["image"]).ShouldNotEndWith(":latest", name);
            }
        }
    }

    [Fact]
    public void Services_use_liveness_for_restarts_readiness_for_traffic_and_sleep_before_draining()
    {
        var rendered = Render();

        foreach (var name in DotNetServices)
        {
            var container = AppContainer(rendered.Single("Deployment", name));
            Str(container["livenessProbe"]!["httpGet"]!["path"]).ShouldBe("/health/live", name);
            Str(container["startupProbe"]!["httpGet"]!["path"]).ShouldBe("/health/live", name);
            Str(container["readinessProbe"]!["httpGet"]!["path"]).ShouldBe("/health/ready", name);
            Str(container["lifecycle"]!["preStop"]!["sleep"]!["seconds"]).ShouldBe("5", name);
        }
    }

    [Fact]
    public void The_grace_period_covers_the_pre_stop_sleep_and_the_drain_timeout()
    {
        var rendered = Render("shutdown.timeoutSeconds=90", "shutdown.preStopSeconds=10");

        foreach (var name in DotNetServices)
        {
            var deployment = rendered.Single("Deployment", name);
            Env(AppContainer(deployment))["Shutdown__Timeout"].ShouldBe("00:01:30", name);
            int.Parse(Str(PodSpec(deployment)["terminationGracePeriodSeconds"]), System.Globalization.CultureInfo.InvariantCulture)
                .ShouldBeGreaterThan(10 + 90, name);
        }
    }

    [Fact]
    public void Services_with_a_database_migrate_in_an_init_container_before_they_start()
    {
        var rendered = Render();

        foreach (var name in WithDatabase)
        {
            var init = Items(PodSpec(rendered.Single("Deployment", name))["initContainers"]).Single();
            Str(init["name"]).ShouldBe("migrate");
            Str(init["image"]).ShouldBe(Str(AppContainer(rendered.Single("Deployment", name))["image"]), "the same build migrates and serves");
            Str(init["args"]![0]).ShouldBe("--Database:MigrateAndExit=true");
        }

        PodSpec(rendered.Single("Deployment", "gateway"))["initContainers"].ShouldBeNull();
    }

    [Fact]
    public void Credentials_only_ever_come_from_secrets()
    {
        var rendered = Render();

        foreach (var deployment in rendered.OfKind("Deployment"))
        {
            foreach (var (key, value) in Containers(deployment).SelectMany(Env))
            {
                if (key.StartsWith("ConnectionStrings__", StringComparison.Ordinal))
                {
                    value.ShouldNotContain("Dev_Passw0rd!");
                    if (value.Contains("Password=", StringComparison.Ordinal))
                    {
                        value.ShouldContain("Password=$(SQL_PASSWORD)", customMessage: key);
                    }
                }
            }
        }

        var identity = rendered.Single("Deployment", "identity");
        Env(AppContainer(identity))["Identity__SigningKey__PrivateKeyPem"].ShouldBe("secret:oms-identity-signing-key/private-key.pem");
        Env(AppContainer(identity)).ShouldNotContainKey("Identity__SeedAdmin__Password", "only the migration seeds the admin");
        Env(Items(PodSpec(identity)["initContainers"]).Single())["Identity__SeedAdmin__Password"].ShouldBe("secret:oms-identity-seed-admin/password");
    }

    [Fact]
    public void The_signing_key_is_generated_once_and_kept_unless_one_is_supplied()
    {
        var generated = Render().Single("Secret", "oms-identity-signing-key");
        Str(generated["metadata"]!["annotations"]!["helm.sh/resource-policy"]).ShouldBe("keep");
        System.Text.Encoding.ASCII.GetString(Convert.FromBase64String(Str(generated["data"]!["private-key.pem"])))
            .ShouldStartWith("-----BEGIN RSA PRIVATE KEY-----");

        var supplied = Render("identity.signingKey.existingSecret=vault-signing-key");
        supplied.Has("Secret", "oms-identity-signing-key").ShouldBeFalse();
        Env(AppContainer(supplied.Single("Deployment", "identity")))["Identity__SigningKey__PrivateKeyPem"].ShouldBe("secret:vault-signing-key/private-key.pem");
    }

    [Fact]
    public void The_gateway_routes_every_cluster_in_its_appsettings_to_the_in_cluster_service()
    {
        // Guards against drift: a route added to appsettings.json without a destination here would 404 in the cluster.
        var appsettings = JsonNode.Parse(File.ReadAllText(Path.Combine(Helm.RepositoryRoot, "src", "Gateway", "Gateway.Api", "appsettings.json")))!;
        var clusters = appsettings["ReverseProxy"]!["Clusters"]!.AsObject().Select(c => c.Key).ToList();
        var env = Env(AppContainer(Render().Single("Deployment", "gateway")));

        clusters.ShouldNotBeEmpty();
        foreach (var cluster in clusters)
        {
            env[$"ReverseProxy__Clusters__{cluster}__Destinations__primary__Address"].ShouldBe($"http://{cluster}:8080/");
        }

        env["Gateway__TrustedProxies__0"].ShouldBe("10.0.0.0/8");
    }

    [Fact]
    public void The_load_test_values_lift_the_gateway_rate_limits_as_whole_numbers()
    {
        // Helm renders big YAML numbers as floats ("1e+06"), which the gateway can't bind to an int: found by k6.
        var rendered = Helm.Template("oms", ["values-local.yaml", "values-loadtest.yaml"]);
        var env = Env(AppContainer(rendered.Single("Deployment", "gateway")));

        env["Gateway__RateLimits__PerUser__PermitLimit"].ShouldBe("1000000");
        env["Gateway__RateLimits__Auth__PermitLimit"].ShouldBe("100000");
    }

    [Fact]
    public void Without_keda_cpu_bound_services_get_an_hpa_and_the_hpa_owns_their_replica_count()
    {
        var rendered = Render();

        rendered.OfKind("HorizontalPodAutoscaler").Select(Name).Order().ShouldBe(["catalog", "gateway", "ordering"]);
        rendered.OfKind("ScaledObject").ShouldBeEmpty();
        foreach (var name in new[] { "catalog", "gateway", "ordering" })
        {
            rendered.Single("Deployment", name)["spec"]!["replicas"].ShouldBeNull(name);
        }

        Str(rendered.Single("Deployment", "payment")["spec"]!["replicas"]).ShouldBe("1");
    }

    [Fact]
    public void With_keda_queue_and_stream_consumers_scale_on_backlog_and_never_also_on_cpu()
    {
        var rendered = Render("keda.enabled=true");

        var scaled = rendered.OfKind("ScaledObject").ToDictionary(Name);
        scaled.Keys.Order().ShouldBe(["inventory", "payment", "shipping", "tracking"]);
        var payment = Items(scaled["payment"]["spec"]!["triggers"]).Single();
        Str(payment["type"]).ShouldBe("rabbitmq");
        Str(payment["metadata"]!["queueName"]).ShouldBe("payment");
        Str(payment["authenticationRef"]!["name"]).ShouldBe("oms-rabbitmq");
        var tracking = Items(scaled["tracking"]["spec"]!["triggers"]).Single();
        Str(tracking["type"]).ShouldBe("kafka");
        Str(tracking["metadata"]!["consumerGroup"]).ShouldBe("tracking");

        var hpas = rendered.OfKind("HorizontalPodAutoscaler").Select(Name).ToList();
        foreach (var name in scaled.Keys)
        {
            hpas.ShouldNotContain(name);
            rendered.Single("Deployment", name)["spec"]!["replicas"].ShouldBeNull(name);
        }

        rendered.Has("TriggerAuthentication", "oms-rabbitmq").ShouldBeTrue();
    }

    [Fact]
    public void Only_the_gateway_reaches_the_services_and_everyone_reaches_identity_for_its_keys()
    {
        var rendered = Render();

        rendered.Has("NetworkPolicy", "oms-default-deny-ingress").ShouldBeTrue();
        Items(rendered.Single("NetworkPolicy", "gateway-ingress")["spec"]!["ingress"]).Single()["from"].ShouldBeNull("the edge is public");

        var payment = Items(Items(rendered.Single("NetworkPolicy", "payment-ingress")["spec"]!["ingress"]).Single()["from"]).ToList();
        Str(payment.Single()["podSelector"]!["matchLabels"]!["app.kubernetes.io/name"]).ShouldBe("gateway");

        var identity = Items(Items(rendered.Single("NetworkPolicy", "identity-ingress")["spec"]!["ingress"]).Single()["from"]).ToList();
        identity.ShouldContain(peer => Str(peer["podSelector"]!["matchLabels"]!["app.kubernetes.io/part-of"]) == "oms");
    }

    [Fact]
    public void Images_come_from_the_configured_registry_and_tag()
    {
        var rendered = Helm.Template("oms", set: ["image.registry=ghcr.io/acme", "image.tag=1.4.2"]);

        Str(AppContainer(rendered.Single("Deployment", "ordering"))["image"]).ShouldBe("ghcr.io/acme/oms/ordering:1.4.2");
        Str(AppContainer(rendered.Single("Deployment", "web"))["image"]).ShouldBe("ghcr.io/acme/oms/web:1.4.2");
    }

    [Fact]
    public void By_default_nothing_is_exposed_outside_the_cluster()
    {
        var rendered = Helm.Template("oms");

        rendered.OfKind("Service").ShouldAllBe(s => s["spec"]!["type"] == null);
        rendered.OfKind("HTTPRoute").ShouldBeEmpty();
    }

    [Fact]
    public void Gateway_api_sends_api_and_hub_traffic_to_the_gateway_and_the_rest_to_the_ui()
    {
        var rendered = Helm.Template("oms", set: ["expose.gatewayApi.enabled=true", "expose.gatewayApi.hostname=oms.example.com"]);

        Str(rendered.Single("Gateway", "oms")["spec"]!["gatewayClassName"]).ShouldBe("eg");
        var rules = Items(rendered.Single("HTTPRoute", "oms")["spec"]!["rules"]).ToList();
        Items(rules[0]["matches"]).Select(m => Str(m["path"]!["value"])).ShouldBe(["/api", "/hubs"]);
        Str(Items(rules[0]["backendRefs"]).Single()["name"]).ShouldBe("gateway");
        Str(Items(rules[1]["backendRefs"]).Single()["name"]).ShouldBe("web");
    }

    [Fact]
    public void Locally_the_gateway_and_ui_are_published_through_load_balancers()
    {
        var rendered = Render();

        Str(rendered.Single("Service", "gateway-public")["spec"]!["type"]).ShouldBe("LoadBalancer");
        Str(Items(rendered.Single("Service", "gateway-public")["spec"]!["ports"]).Single()["port"]).ShouldBe("5100");
        Str(Items(rendered.Single("Service", "web-public")["spec"]!["ports"]).Single()["port"]).ShouldBe("5173");
    }
}
