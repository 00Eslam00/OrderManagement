using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace SystemTests;

/// <summary>
/// Runs <c>docker compose</c> against the stack in <c>OMS_COMPOSE_FILE</c> (the system's
/// <c>deploy/docker-compose/docker-compose.yml</c>); chaos tests are skipped without it.
/// </summary>
internal static class Compose
{
    /// <summary>Every long-running container of the system; the steady state needs all of them up.</summary>
    public static readonly string[] Services =
    [
        "sqlserver", "rabbitmq", "kafka", "redis",
        "identity", "catalog", "inventory", "ordering", "payment", "shipping", "tracking", "gateway",
    ];

    public static string? File { get; } = Environment.GetEnvironmentVariable("OMS_COMPOSE_FILE") is { Length: > 0 } file
        ? Path.GetFullPath(file)
        : null;

    public static void Require()
    {
        SystemUnderTest.Require();
        if (File is null)
        {
            Assert.Skip("Set OMS_COMPOSE_FILE (deploy/docker-compose/docker-compose.yml) to run chaos experiments against the running compose stack.");
        }
    }

    public static async Task<string> Run(params string[] args)
    {
        var start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in (string[])["compose", "-f", File!, .. args])
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"docker compose {string.Join(' ', args)} failed: {await error}");
        }

        return await output;
    }

    /// <summary>SIGKILL, no grace period: a crash, not a shutdown. Docker doesn't restart a killed container.</summary>
    public static Task Crash(string service) => Run("kill", service);

    public static Task Stop(string service) => Run("stop", service);

    /// <summary>Starts the container again and waits until it runs (and is healthy, where it has a health check).</summary>
    public static async Task Start(string service)
    {
        await Run("start", service);
        await WaitUp(service);
    }

    public static async Task WaitUp(string service)
    {
        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (true)
        {
            var state = (await Run("ps", "-a", "--format", "{{.State}} {{.Health}}", service)).Trim();
            if (state is "running" or "running healthy")
            {
                return;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"{service} is '{state}', not up.");
            }

            await Task.Delay(1000, TestContext.Current.CancellationToken);
        }
    }
}

/// <summary>
/// Chaos experiments (ADR-0018). Each one states a steady-state hypothesis, breaks something real in the compose stack, and
/// checks that no order is lost, stuck or duplicated once the fault is gone. They run alone: they disturb the system.
/// </summary>
[Collection(nameof(ChaosTests))]
public sealed class ChaosTests(SystemUnderTest system) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Steady state before every experiment: every container up and every service reachable through the gateway.
    /// The gateway re-admits a recovered service only after its next successful probe, so the previous experiment's
    /// fault must be fully healed first, or this one would measure that.
    /// </summary>
    public async ValueTask InitializeAsync()
    {
        if (SystemUnderTest.BaseAddress is null || Compose.File is null)
        {
            return;
        }

        foreach (var service in Compose.Services)
        {
            await Compose.WaitUp(service);
        }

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
        Compose.Require();
        var lamp = await system.StockProduct(50);

        var orders = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            orders.Add(await system.Alice.PlaceOrder(lines: (lamp, 1)));
        }

        await Compose.Crash("payment");
        try
        {
            // Placed while Payment is dead: their authorizations wait in its queue.
            for (var i = 0; i < 5; i++)
            {
                orders.Add(await system.Alice.PlaceOrder(lines: (lamp, 1)));
            }

            await Task.Delay(2000, Ct);
        }
        finally
        {
            await Compose.Start("payment");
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
        Compose.Require();
        var lamp = await system.StockProduct(20);

        await Compose.Stop("rabbitmq");
        try
        {

            // The outbox keeps the HTTP side independent of the broker: placing an order is a database write.
            var during = new List<Guid>();
            for (var i = 0; i < 3; i++)
            {
                during.Add(await system.Alice.PlaceOrder(lines: (lamp, 1)));
            }

            (await system.Alice.Get($"/api/v1/orders/{during[0]}")).GetProperty("status").GetString().ShouldBe("Pending");

            await Compose.Start("rabbitmq");
            await system.Alice.WaitForOrders(during, "Delivered", timeoutSeconds: 240);
        }
        finally
        {
            await Compose.Start("rabbitmq");
        }
    }

    [Fact]
    public async Task A_kafka_outage_delays_delivery_updates_but_loses_none()
    {
        Compose.Require();
        var lamp = await system.StockProduct(5);
        var orderId = await system.Bob.PlaceOrder(lines: (lamp, 1));
        await system.Bob.WaitForOrder(orderId, "Shipped");

        // Deliveries reach Ordering and Tracking over Kafka; the courier keeps writing them to Shipping's outbox.
        await Compose.Crash("kafka");
        try
        {
            await Task.Delay(5000, Ct);
        }
        finally
        {
            await Compose.Start("kafka");
        }

        await system.Bob.WaitForOrder(orderId, "Delivered", timeoutSeconds: 240);
        await OmsClient.Eventually(
            async () => (await system.Bob.Get($"/api/v1/tracking/{orderId}")).GetProperty("status").GetString() == "Delivered",
            "the tracking projection catches up",
            timeoutSeconds: 120);
    }

    [Fact]
    public async Task Clients_that_retry_with_an_idempotency_key_through_an_ordering_crash_get_exactly_one_order_each()
    {
        Compose.Require();
        var lamp = await system.StockProduct(30);
        var keys = Enumerable.Range(0, 10).Select(_ => Guid.NewGuid().ToString()).ToList();
        var placed = new Dictionary<string, Guid>();

        var crash = Task.Run(async () =>
        {
            await Task.Delay(300, Ct);
            await Compose.Crash("ordering");
            await Task.Delay(2000, Ct);
            await Compose.Start("ordering");
        }, Ct);

        foreach (var key in keys)
        {
            placed[key] = await PlaceWithRetries(key, lamp);
        }

        await crash;
        placed.Values.Distinct().Count().ShouldBe(keys.Count);

        // "running" isn't serving: wait until the restarted service answers through the gateway again.
        await OmsClient.Eventually(
            async () => (await system.Alice.Send(HttpMethod.Get, "/api/v1/orders?pageSize=1")).StatusCode == HttpStatusCode.OK,
            "Ordering serves again",
            timeoutSeconds: 90);
        await system.Alice.WaitForOrders(placed.Values, "Delivered");
        await OmsClient.Eventually(
            async () => (await system.Admin.Get($"/api/v1/stock/{lamp.Id}")).GetProperty("quantityOnHand").GetInt32() == 20,
            "one unit per key left the warehouse");
    }

    [Fact]
    public async Task While_identity_is_down_signed_in_users_keep_ordering_and_the_gateway_fails_sign_in_fast()
    {
        Compose.Require();
        var lamp = await system.StockProduct(5);

        await Compose.Stop("identity");
        try
        {
            // Services validate tokens with the signing keys they already fetched.
            var orderId = await system.Bob.PlaceOrder(lines: (lamp, 1));
            await system.Bob.WaitForOrder(orderId, "Shipped");

            // The first sign-ins fail once the gateway gives up connecting: within its 2 s connect timeout, or once a
            // stopped container's name fails to resolve (seconds on Docker Desktop, whose host resolver answers for
            // unknown names; .NET can't abandon that lookup). Its health checks then take Identity out of rotation,
            // and from then on every sign-in is answered at once instead of waiting on a dead service.
            await OmsClient.Eventually(
                async () =>
                {
                    var watch = Stopwatch.StartNew();
                    var login = await system.Anonymous.Send(HttpMethod.Post, "/api/v1/auth/login", new { email = "nobody@oms.local", password = "x" });
                    login.StatusCode.ShouldBeOneOf(HttpStatusCode.ServiceUnavailable, HttpStatusCode.BadGateway, HttpStatusCode.GatewayTimeout);
                    return login.StatusCode == HttpStatusCode.ServiceUnavailable && watch.Elapsed < TimeSpan.FromSeconds(1);
                },
                "the gateway takes Identity out of rotation and answers sign-ins at once",
                timeoutSeconds: 60);
        }
        finally
        {
            await Compose.Start("identity");
        }

        await OmsClient.Eventually(
            async () => (await system.Anonymous.Send(HttpMethod.Post, "/api/v1/auth/login", new { email = "nobody@oms.local", password = "x" })).StatusCode
                is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest,
            "sign-in works again",
            timeoutSeconds: 90);
    }

    /// <summary>A minute of retries: the gateway re-admits a restarted service after its next active probe.</summary>
    private const int MaxAttempts = 120;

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

                if (attempt == MaxAttempts || (int)response.StatusCode < 500)
                {
                    throw new ShouldAssertException($"Placing order {key} failed: {response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
                }
            }
            catch (HttpRequestException) when (attempt < MaxAttempts)
            {
                // The connection died with the container: exactly the case the idempotency key exists for.
            }

            await Task.Delay(500, Ct);
        }
    }
}

[CollectionDefinition(nameof(ChaosTests), DisableParallelization = true)]
public sealed class ChaosRunsAlone;
