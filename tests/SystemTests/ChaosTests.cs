using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace SystemTests;

/// <summary>Runs kubectl against the namespace in <c>OMS_K8S_NAMESPACE</c>; chaos tests are skipped without it.</summary>
internal static class Kubectl
{
    public static string? Namespace { get; } = Environment.GetEnvironmentVariable("OMS_K8S_NAMESPACE") is { Length: > 0 } ns ? ns : null;

    public static void Require()
    {
        SystemUnderTest.Require();
        if (Namespace is null)
        {
            Assert.Skip("Set OMS_K8S_NAMESPACE (e.g. oms) to run chaos experiments against the cluster in the current kube context.");
        }
    }

    public static async Task<string> Run(params string[] args)
    {
        var start = new ProcessStartInfo("kubectl") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add("-n");
        start.ArgumentList.Add(Namespace!);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"kubectl {string.Join(' ', args)} failed: {await error}");
        }

        return await output;
    }

    /// <summary>SIGKILL, no grace period: a crash, not a shutdown.</summary>
    public static Task Crash(string pod) => Run("delete", "pod", pod, "--grace-period=0", "--force", "--wait=false");

    public static async Task<string> APodOf(string app) =>
        (await Run("get", "pods", "-l", $"app.kubernetes.io/name={app}", "-o", "jsonpath={.items[0].metadata.name}")).Trim();

    public static Task WaitReady(string kind, string name) => Run("rollout", "status", $"{kind}/{name}", "--timeout=300s");
}

/// <summary>
/// Chaos experiments (ADR-0018). Each one states a steady-state hypothesis, breaks something real in the cluster, and
/// checks that no order is lost, stuck or duplicated once the fault is gone. They run alone: they disturb the system.
/// </summary>
[Collection(nameof(ChaosTests))]
public sealed class ChaosTests(SystemUnderTest system) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Steady state before every experiment: all pods ready and every service reachable through the gateway. The
    /// gateway re-admits a recovered service only after its next successful probe, so the previous experiment's
    /// fault must be fully healed first, or this one would measure that.
    /// </summary>
    public async ValueTask InitializeAsync()
    {
        if (SystemUnderTest.BaseAddress is null || Kubectl.Namespace is null)
        {
            return;
        }

        await Kubectl.Run("wait", "--for=condition=Ready", "pods", "--all", "--timeout=300s");
        string[] probes = ["/api/v1/products", "/api/v1/orders", $"/api/v1/stock/{Guid.NewGuid()}", $"/api/v1/payments/{Guid.NewGuid()}",
            $"/api/v1/shipments/{Guid.NewGuid()}", $"/api/v1/tracking/{Guid.NewGuid()}"];
        await OmsClient.Eventually(
            async () =>
            {
                foreach (var path in probes)
                {
                    var status = (await system.Admin.Send(HttpMethod.Get, path)).StatusCode;
                    if (status is HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout)
                    {
                        return false;
                    }
                }

                return true;
            },
            "every service answers through the gateway",
            timeoutSeconds: 180);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_payment_service_crash_mid_workflow_loses_no_orders_and_charges_each_once()
    {
        Kubectl.Require();
        var lamp = await system.StockProduct(50);

        var orders = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            orders.Add(await system.Alice.PlaceOrder(lines: (lamp, 1)));
        }

        await Kubectl.Crash(await Kubectl.APodOf("payment"));
        for (var i = 0; i < 5; i++)
        {
            orders.Add(await system.Alice.PlaceOrder(lines: (lamp, 1)));
        }

        await system.Alice.WaitForOrders(orders, "Delivered");
        foreach (var id in orders)
        {
            (await system.Admin.Get($"/api/v1/payments/{id}")).GetProperty("status").GetString().ShouldBe("Authorized");
            await Task.Delay(700, Ct); // stay inside the per-user rate limit
        }

        await OmsClient.Eventually(
            async () => (await system.Admin.Get($"/api/v1/stock/{lamp.Id}")).GetProperty("quantityOnHand").GetInt32() == 40,
            "exactly ten units left the warehouse");
    }

    [Fact]
    public async Task Orders_are_accepted_while_rabbitmq_is_down_and_complete_when_it_returns()
    {
        Kubectl.Require();
        var lamp = await system.StockProduct(20);

        await Kubectl.Run("scale", "statefulset/rabbitmq", "--replicas=0");
        try
        {
            await Kubectl.Run("wait", "--for=delete", "pod/rabbitmq-0", "--timeout=120s");

            // The outbox keeps the HTTP side independent of the broker: placing an order is a database write.
            var during = new List<Guid>();
            for (var i = 0; i < 3; i++)
            {
                during.Add(await system.Alice.PlaceOrder(lines: (lamp, 1)));
            }

            (await system.Alice.Get($"/api/v1/orders/{during[0]}")).GetProperty("status").GetString().ShouldBe("Pending");

            await Kubectl.Run("scale", "statefulset/rabbitmq", "--replicas=1");
            await Kubectl.WaitReady("statefulset", "rabbitmq");
            await system.Alice.WaitForOrders(during, "Delivered", timeoutSeconds: 240);
        }
        finally
        {
            await Kubectl.Run("scale", "statefulset/rabbitmq", "--replicas=1");
            await Kubectl.WaitReady("statefulset", "rabbitmq");
        }
    }

    [Fact]
    public async Task A_kafka_outage_delays_delivery_updates_but_loses_none()
    {
        Kubectl.Require();
        var lamp = await system.StockProduct(5);
        var orderId = await system.Bob.PlaceOrder(lines: (lamp, 1));
        await system.Bob.WaitForOrder(orderId, "Shipped");

        // Deliveries reach Ordering and Tracking over Kafka; the courier keeps writing them to Shipping's outbox.
        await Kubectl.Crash("kafka-0");
        await Kubectl.WaitReady("statefulset", "kafka");

        await system.Bob.WaitForOrder(orderId, "Delivered", timeoutSeconds: 240);
        await OmsClient.Eventually(
            async () => (await system.Bob.Get($"/api/v1/tracking/{orderId}")).GetProperty("status").GetString() == "Delivered",
            "the tracking projection catches up",
            timeoutSeconds: 120);
    }

    [Fact]
    public async Task Clients_that_retry_with_an_idempotency_key_through_an_ordering_crash_get_exactly_one_order_each()
    {
        Kubectl.Require();
        var lamp = await system.StockProduct(30);
        var keys = Enumerable.Range(0, 10).Select(_ => Guid.NewGuid().ToString()).ToList();
        var placed = new Dictionary<string, Guid>();

        var crash = Task.Run(async () =>
        {
            await Task.Delay(300, Ct);
            await Kubectl.Crash(await Kubectl.APodOf("ordering"));
        }, Ct);

        foreach (var key in keys)
        {
            placed[key] = await PlaceWithRetries(key, lamp);
        }

        await crash;
        placed.Values.Distinct().Count().ShouldBe(keys.Count);
        await system.Alice.WaitForOrders(placed.Values, "Delivered");
        await OmsClient.Eventually(
            async () => (await system.Admin.Get($"/api/v1/stock/{lamp.Id}")).GetProperty("quantityOnHand").GetInt32() == 20,
            "one unit per key left the warehouse");
        await Kubectl.WaitReady("deployment", "ordering");
    }

    [Fact]
    public async Task While_identity_is_down_signed_in_users_keep_ordering_and_sign_in_fails_fast()
    {
        Kubectl.Require();
        var lamp = await system.StockProduct(5);

        await Kubectl.Run("scale", "deployment/identity", "--replicas=0");
        try
        {
            await Kubectl.Run("wait", "--for=delete", "pod", "-l", "app.kubernetes.io/name=identity", "--timeout=120s");

            // Services validate tokens with the signing keys they already fetched.
            var orderId = await system.Bob.PlaceOrder(lines: (lamp, 1));
            await system.Bob.WaitForOrder(orderId, "Shipped");

            var watch = Stopwatch.StartNew();
            var login = await system.Anonymous.Send(HttpMethod.Post, "/api/v1/auth/login", new { email = "nobody@oms.local", password = "x" });
            login.StatusCode.ShouldBeOneOf(HttpStatusCode.ServiceUnavailable, HttpStatusCode.BadGateway);
            watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5), "the gateway doesn't hang on a dead service");
        }
        finally
        {
            await Kubectl.Run("scale", "deployment/identity", "--replicas=1");
            await Kubectl.WaitReady("deployment", "identity");
        }

        await OmsClient.Eventually(
            async () => (await system.Anonymous.Send(HttpMethod.Post, "/api/v1/auth/login", new { email = "nobody@oms.local", password = "x" })).StatusCode
                is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest,
            "sign-in works again",
            timeoutSeconds: 90);
    }

    private async Task<Guid> PlaceWithRetries(string key, Product product)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var response = await system.Alice.Send(HttpMethod.Post, "/api/v1/orders", OmsClient.Order((product, 1)), key);
                if (response.StatusCode == HttpStatusCode.Created)
                {
                    return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
                }

                if (attempt == 20 || (int)response.StatusCode < 500)
                {
                    throw new ShouldAssertException($"Placing order {key} failed: {response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
                }
            }
            catch (HttpRequestException) when (attempt < 20)
            {
                // The connection died with the pod: exactly the case the idempotency key exists for.
            }

            await Task.Delay(500, Ct);
        }
    }
}

[CollectionDefinition(nameof(ChaosTests), DisableParallelization = true)]
public sealed class ChaosRunsAlone;
