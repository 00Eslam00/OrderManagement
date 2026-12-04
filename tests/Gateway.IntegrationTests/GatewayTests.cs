using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using TestSupport;

namespace Gateway.IntegrationTests;

public sealed class GatewayTests(GatewayFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A client for one user, so rate-limit partitions don't collide across tests.</summary>
    private HttpClient UserClient(Guid? userId = null)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Instance.Customer(userId ?? Guid.NewGuid()));
        return client;
    }

    public static TheoryData<string, string> Routes() => new()
    {
        { "/api/v1/auth/login", "/identity/api/v1/auth/login" },
        { "/api/v1/users/me", "/identity/api/v1/users/me" },
        { "/api/v1/orders", "/ordering/api/v1/orders" },
        { "/api/v1/orders/0193a6f0-0000-7000-8000-000000000001/cancel", "/ordering/api/v1/orders/0193a6f0-0000-7000-8000-000000000001/cancel" },
        { "/api/v1/products?search=lamp", "/catalog/api/v1/products" },
        { "/api/v1/stock/0193a6f0-0000-7000-8000-000000000001", "/inventory/api/v1/stock/0193a6f0-0000-7000-8000-000000000001" },
        { "/api/v1/reservations", "/inventory/api/v1/reservations" },
        { "/api/v1/payments/0193a6f0-0000-7000-8000-000000000001", "/payment/api/v1/payments/0193a6f0-0000-7000-8000-000000000001" },
        { "/api/v1/shipments/0193a6f0-0000-7000-8000-000000000001", "/shipping/api/v1/shipments/0193a6f0-0000-7000-8000-000000000001" },
        { "/api/v1/tracking/0193a6f0-0000-7000-8000-000000000001", "/tracking/api/v1/tracking/0193a6f0-0000-7000-8000-000000000001" },
        { "/hubs/tracking/negotiate?negotiateVersion=1", "/tracking/hubs/tracking/negotiate" },
    };

    [Fact]
    public async Task Live_tracking_connections_are_not_rate_limited()
    {
        // Long polling and reconnects make many hub requests; they must not eat the user's API budget.
        var client = UserClient();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < GatewayFactory.PerUserLimit * 2; i++)
        {
            statuses.Add((await client.PostAsync("/hubs/tracking/negotiate?negotiateVersion=1", null, Ct)).StatusCode);
        }

        statuses.ShouldAllBe(s => s == HttpStatusCode.OK);
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Each_api_prefix_is_routed_to_its_service(string requested, string arrived)
    {
        var response = await UserClient().GetAsync(requested, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GatewayFactory.Echo(response)).GetProperty("path").GetString().ShouldBe(arrived);
    }

    [Fact]
    public async Task Query_strings_and_the_bearer_token_are_forwarded_untouched()
    {
        var client = UserClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/products?search=lamp&page=2");
        request.Headers.Add(GatewayFactory.ClientIpHeader, "203.0.113.9");

        var echo = await GatewayFactory.Echo(await client.SendAsync(request, Ct));

        echo.GetProperty("query").GetString().ShouldBe("?search=lamp&page=2");
        echo.GetProperty("authorization").GetString().ShouldBe(client.DefaultRequestHeaders.Authorization!.ToString());
        echo.GetProperty("forwardedFor").GetString().ShouldBe("203.0.113.9"); // services can see the real caller
    }

    [Fact]
    public async Task A_correlation_id_is_created_when_missing_and_returned_to_the_caller()
    {
        var response = await UserClient().GetAsync("/api/v1/orders", Ct);

        var returned = response.Headers.GetValues("X-Correlation-Id").Single();
        Guid.TryParse(returned, out _).ShouldBeTrue();
        (await GatewayFactory.Echo(response)).GetProperty("correlationId").GetString().ShouldBe(returned);
    }

    [Fact]
    public async Task A_well_formed_client_correlation_id_is_kept_and_a_malformed_one_replaced()
    {
        var client = UserClient();

        var kept = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders");
        kept.Headers.Add("X-Correlation-Id", "checkout-42");
        var keptResponse = await client.SendAsync(kept, Ct);

        var bad = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders");
        bad.Headers.Add("X-Correlation-Id", "<script>alert(1)</script>");
        var badResponse = await client.SendAsync(bad, Ct);

        keptResponse.Headers.GetValues("X-Correlation-Id").Single().ShouldBe("checkout-42");
        (await GatewayFactory.Echo(keptResponse)).GetProperty("correlationId").GetString().ShouldBe("checkout-42");
        Guid.TryParse(badResponse.Headers.GetValues("X-Correlation-Id").Single(), out _).ShouldBeTrue();
    }

    [Fact]
    public async Task Each_user_gets_their_own_request_budget()
    {
        var greedy = UserClient();
        var responses = new List<HttpResponseMessage>();
        for (var i = 0; i <= GatewayFactory.PerUserLimit; i++)
        {
            responses.Add(await greedy.GetAsync("/api/v1/orders", Ct));
        }

        responses.Take(GatewayFactory.PerUserLimit).ShouldAllBe(r => r.StatusCode == HttpStatusCode.OK);
        var rejected = responses[^1];
        rejected.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        rejected.Headers.RetryAfter.ShouldNotBeNull();
        var problem = await rejected.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe("RateLimit.Exceeded");

        // Someone else is unaffected by the greedy user.
        (await UserClient().GetAsync("/api/v1/orders", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Login_attempts_are_limited_more_strictly()
    {
        var client = factory.CreateClient();
        var request = () => new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = new StringContent("""{"email":"a@b.c","password":"x"}""", System.Text.Encoding.UTF8, "application/json"),
        };
        // Auth routes are limited per client address; a fresh address gives this test its own budget.
        var address = $"198.51.100.{Random.Shared.Next(2, 250)}";
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i <= GatewayFactory.AuthLimit; i++)
        {
            var message = request();
            message.Headers.Add(GatewayFactory.ClientIpHeader, address);
            statuses.Add((await client.SendAsync(message, Ct)).StatusCode);
        }

        statuses.Take(GatewayFactory.AuthLimit).ShouldAllBe(s => s == HttpStatusCode.OK);
        statuses[^1].ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Unknown_paths_are_not_found()
    {
        (await UserClient().GetAsync("/api/v1/nothing-here", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_gateway_has_its_own_anonymous_health_check()
    {
        (await factory.CreateClient().GetAsync("/health", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_service_that_reports_unready_is_taken_out_of_rotation_until_it_recovers()
    {
        var client = UserClient();
        const string path = "/api/v1/payments/0193a6f0-0000-7000-8000-000000000001";

        GatewayFactory.Unready["payment"] = true;
        try
        {
            // Active probes (GET /health/ready) mark the only destination unhealthy: fail fast instead of queueing work.
            await GatewayFactory.Eventually(
                async () => (await client.GetAsync(path, Ct)).StatusCode == HttpStatusCode.ServiceUnavailable,
                "the gateway stops routing to the unready service");
            (await UserClient().GetAsync("/api/v1/orders", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK, "other services are unaffected");
        }
        finally
        {
            GatewayFactory.Unready["payment"] = false;
        }

        await GatewayFactory.Eventually(
            async () => (await UserClient().GetAsync(path, Ct)).StatusCode == HttpStatusCode.OK,
            "traffic returns once the service is ready again");
    }
}

/// <summary>
/// In a cluster every request reaches the gateway through a proxy (the web pod's nginx, a load balancer). Unless the
/// gateway trusts X-Forwarded-For from those proxies, all users share one per-address login budget.
/// </summary>
public sealed class ForwardedClientAddressTests(GatewayFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpStatusCode> Login(string connectingAddress, string? forwardedFor)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = new StringContent("""{"email":"a@b.c","password":"x"}""", System.Text.Encoding.UTF8, "application/json"),
        };
        message.Headers.Add(GatewayFactory.ClientIpHeader, connectingAddress);
        if (forwardedFor is not null)
        {
            message.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        return (await factory.CreateClient().SendAsync(message, Ct)).StatusCode;
    }

    private static string RandomAddress(string prefix) => $"{prefix}.{Random.Shared.Next(2, 250)}";

    [Fact]
    public async Task Behind_a_trusted_proxy_each_client_gets_its_own_login_budget()
    {
        var proxy = RandomAddress("10.20.30");
        var greedy = RandomAddress("203.0.113");
        var other = greedy == "203.0.113.1" ? "203.0.113.250" : "203.0.113.1";

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i <= GatewayFactory.AuthLimit; i++)
        {
            statuses.Add(await Login(proxy, greedy));
        }

        statuses[^1].ShouldBe(HttpStatusCode.TooManyRequests, "the greedy client used up its own budget");
        (await Login(proxy, other)).ShouldBe(HttpStatusCode.OK, "another client behind the same proxy is unaffected");
    }

    [Fact]
    public async Task X_forwarded_for_from_an_untrusted_caller_is_ignored()
    {
        // Otherwise anyone could dodge the limit by inventing a new address per request.
        var caller = RandomAddress("192.0.2");
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i <= GatewayFactory.AuthLimit; i++)
        {
            statuses.Add(await Login(caller, RandomAddress("203.0.113")));
        }

        statuses[^1].ShouldBe(HttpStatusCode.TooManyRequests);
    }
}
