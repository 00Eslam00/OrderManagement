using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

[assembly: AssemblyFixture(typeof(SystemTests.SystemUnderTest))]

namespace SystemTests;

/// <summary>
/// A deployed OMS, reached only through its public gateway, the way clients reach it. Configure with:
/// <list type="bullet">
/// <item><c>OMS_SYSTEM_URL</c>: the gateway, e.g. http://localhost:5100. Unset: every test is skipped.</item>
/// <item><c>OMS_ADMIN_EMAIL</c> / <c>OMS_ADMIN_PASSWORD</c>: the seeded admin (defaults: the dev account).</item>
/// <item><c>OMS_DECLINE_ABOVE</c>: the simulated card processor's limit (default 5000, as in appsettings).</item>
/// </list>
/// Logins are few (the gateway allows 10 per minute per address), so the fixture signs in three users once.
/// </summary>
public sealed class SystemUnderTest : IAsyncLifetime
{
    public static Uri? BaseAddress { get; } =
        Environment.GetEnvironmentVariable("OMS_SYSTEM_URL") is { Length: > 0 } url ? new Uri(url) : null;

    public static decimal DeclineAbove { get; } = decimal.Parse(
        Environment.GetEnvironmentVariable("OMS_DECLINE_ABOVE") ?? "5000", CultureInfo.InvariantCulture);

    public static void Require()
    {
        if (BaseAddress is null)
        {
            Assert.Skip("Set OMS_SYSTEM_URL to the gateway of a deployed system (e.g. http://localhost:5100) to run system tests.");
        }
    }

    public OmsClient Admin { get; private set; } = null!;

    public OmsClient Alice { get; private set; } = null!;

    public OmsClient Bob { get; private set; } = null!;

    public OmsClient Anonymous { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        if (BaseAddress is null)
        {
            return;
        }

        Anonymous = new OmsClient(BaseAddress, token: null);
        Admin = await OmsClient.SignIn(
            BaseAddress,
            Environment.GetEnvironmentVariable("OMS_ADMIN_EMAIL") ?? "admin@oms.local",
            Environment.GetEnvironmentVariable("OMS_ADMIN_PASSWORD") ?? "Admin_Passw0rd!");
        Alice = await OmsClient.Register(BaseAddress, "Alice");
        Bob = await OmsClient.Register(BaseAddress, "Bob");
    }

    public ValueTask DisposeAsync()
    {
        foreach (var client in new[] { Admin, Alice, Bob, Anonymous })
        {
            client?.Dispose();
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>Adds a product to the catalog and puts <paramref name="quantity"/> in stock (as the admin).</summary>
    public async Task<Product> StockProduct(int quantity, decimal price = 25m, string name = "Desk Lamp")
    {
        var created = await Admin.Send(HttpMethod.Post, "/api/v1/products", new { sku = $"SYS-{Guid.NewGuid():N}"[..20], name, price, currency = "USD" });
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        (await Admin.Send(HttpMethod.Post, "/api/v1/stock", new { productId = id, initialQuantity = quantity })).EnsureSuccessStatusCode();
        return new Product(id, name, price);
    }
}

public sealed record Product(Guid Id, string Name, decimal Price);

/// <summary>One signed-in user (or anonymous) talking to the gateway.</summary>
public sealed class OmsClient : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly HttpClient _http;

    public OmsClient(Uri baseAddress, string? token)
    {
        // The handler times out each attempt; the client's own timeout would also cover Retry-After waits.
        _http = new HttpClient(new RateLimitAware()) { BaseAddress = baseAddress, Timeout = Timeout.InfiniteTimeSpan };
        Token = token;
        if (token is not null)
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
    }

    public string? Token { get; }

    public static async Task<OmsClient> SignIn(Uri baseAddress, string email, string password)
    {
        using var anonymous = new OmsClient(baseAddress, null);
        var response = await anonymous.Send(HttpMethod.Post, "/api/v1/auth/login", new { email, password });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, $"signing in as {email}: {await response.Content.ReadAsStringAsync(Ct)}");
        var token = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("accessToken").GetString()!;
        return new OmsClient(baseAddress, token);
    }

    public static async Task<OmsClient> Register(Uri baseAddress, string name)
    {
        var email = $"{name.ToLowerInvariant()}-{Guid.NewGuid():N}@system-tests.local";
        const string password = "System_Passw0rd!";
        using var anonymous = new OmsClient(baseAddress, null);
        (await anonymous.Send(HttpMethod.Post, "/api/v1/auth/register", new { email, password, fullName = name })).EnsureSuccessStatusCode();
        return await SignIn(baseAddress, email, password);
    }

    public Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body = null, string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return _http.SendAsync(request, Ct);
    }

    public async Task<JsonElement> Get(string path)
    {
        var response = await Send(HttpMethod.Get, path);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, $"GET {path}: {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    /// <summary>Places an order (one line per product) and returns its id.</summary>
    public async Task<Guid> PlaceOrder(string? idempotencyKey = null, params (Product Product, int Quantity)[] lines)
    {
        var response = await Send(HttpMethod.Post, "/api/v1/orders", Order(lines), idempotencyKey ?? Guid.NewGuid().ToString());
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    public static object Order(params (Product Product, int Quantity)[] lines) => new
    {
        shippingAddress = new { street = "7 Tahrir Sq", city = "Cairo", postalCode = "11511", country = "EG" },
        lines = lines.Select(l => new { productId = l.Product.Id, productName = l.Product.Name, unitPrice = l.Product.Price, currency = "USD", quantity = l.Quantity }),
    };

    /// <summary>Polls the order until it reaches <paramref name="status"/>; fails fast if it settles elsewhere.</summary>
    public async Task<JsonElement> WaitForOrder(Guid orderId, string status, int timeoutSeconds = 90)
    {
        string[] terminal = ["Delivered", "Failed", "Cancelled"];
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        JsonElement order = default;
        while (DateTime.UtcNow < deadline)
        {
            order = await Get($"/api/v1/orders/{orderId}");
            var current = order.GetProperty("status").GetString();
            if (current == status)
            {
                return order;
            }

            if (terminal.Contains(current))
            {
                throw new ShouldAssertException($"Order {orderId} ended {current} ({order.GetProperty("statusReason")}), expected {status}.");
            }

            await Task.Delay(1000, Ct);
        }

        throw new TimeoutException($"Order {orderId} is still {order.GetProperty("status")} after {timeoutSeconds}s, expected {status}.");
    }

    /// <summary>
    /// Waits until every order reached <paramref name="status"/>, polling the customer's order list (one request per
    /// round, so many orders don't eat the per-user rate limit). Fails fast on an order that settled elsewhere.
    /// </summary>
    public async Task WaitForOrders(IReadOnlyCollection<Guid> orderIds, string status, int timeoutSeconds = 180)
    {
        string[] terminal = ["Delivered", "Failed", "Cancelled"];
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        var statuses = new Dictionary<Guid, string>();
        while (DateTime.UtcNow < deadline)
        {
            var page = await Get("/api/v1/orders?pageSize=100");
            statuses = page.GetProperty("items").EnumerateArray()
                .ToDictionary(o => o.GetProperty("id").GetGuid(), o => o.GetProperty("status").GetString()!);
            var mine = orderIds.Select(id => statuses.GetValueOrDefault(id, "Unknown")).ToList();
            if (mine.All(s => s == status))
            {
                return;
            }

            if (mine.FirstOrDefault(s => s != status && terminal.Contains(s)) is { } wrong)
            {
                throw new ShouldAssertException($"An order ended {wrong}, expected {status}.");
            }

            await Task.Delay(2000, Ct);
        }

        var pending = orderIds.Where(id => statuses.GetValueOrDefault(id) != status).Select(id => $"{id}={statuses.GetValueOrDefault(id, "Unknown")}");
        throw new TimeoutException($"After {timeoutSeconds}s these orders are not {status}: {string.Join(", ", pending)}");
    }

    public static async Task Eventually(Func<Task<bool>> condition, string because, int timeoutSeconds = 60)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(1000, Ct);
        }

        throw new TimeoutException($"Timed out after {timeoutSeconds}s waiting until {because}.");
    }

    /// <summary>The tracking hub, connected the way the browser does: one WebSocket, no negotiate request.</summary>
    public async Task<HubConnection> ConnectTracking()
    {
        var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(_http.BaseAddress!, "/hubs/tracking"), options =>
            {
                options.AccessTokenProvider = () => Task.FromResult(Token);
                options.SkipNegotiation = true;
                options.Transports = HttpTransportType.WebSockets;
            })
            .Build();
        await hub.StartAsync(Ct);
        return hub;
    }

    public void Dispose() => _http.Dispose();

    /// <summary>Honours the gateway's 429 Retry-After instead of failing: a shared runner can exhaust a budget.</summary>
    private sealed class RateLimitAware() : DelegatingHandler(new HttpClientHandler())
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            for (var attempt = 0; ; attempt++)
            {
                var copy = await Clone(request, cancellationToken);
                using var attemptTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attemptTimeout.CancelAfter(TimeSpan.FromSeconds(30));
                var response = await base.SendAsync(copy, attemptTimeout.Token);
                if (response.StatusCode != HttpStatusCode.TooManyRequests || attempt == 3)
                {
                    return response;
                }

                await Task.Delay(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5), cancellationToken);
            }
        }

        private static async Task<HttpRequestMessage> Clone(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var clone = new HttpRequestMessage(request.Method, request.RequestUri);
            foreach (var header in request.Headers)
            {
                clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            if (request.Content is not null)
            {
                var bytes = await request.Content.ReadAsByteArrayAsync(cancellationToken);
                clone.Content = new ByteArrayContent(bytes);
                foreach (var header in request.Content.Headers)
                {
                    clone.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }

            return clone;
        }
    }
}
