using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using TestSupport;

namespace BuildingBlocks.Web.Tests;

/// <summary>Every service gets the same JWT validation and authorization defaults from AddServiceDefaults.</summary>
public sealed class AuthenticationTests : IAsyncLifetime
{
    private readonly TestTokens _tokens = TestTokens.Instance;
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(_tokens.ServiceSettings);
        builder.AddServiceDefaults();
        builder.Services.AddHealthChecks();

        _app = builder.Build();
        _app.UseServiceDefaults("Test API");
        _app.MapGet("/whoami", (ICurrentUser user) => new { user.Id, user.IsAuthenticated, staff = user.IsStaff() });
        _app.MapGet("/admin-only", () => "ok").RequireAuthorization(AuthorizationPolicies.Admin);
        _app.MapGet("/staff-only", () => "ok").RequireAuthorization(AuthorizationPolicies.Staff);
        _app.MapGet("/hubs/probe", (ICurrentUser user) => new { user.Id });
        _app.MapGet("/api/probe", (ICurrentUser user) => new { user.Id });

        await _app.StartAsync(Ct);
        _client = _app.GetTestClient();
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private Task<HttpResponseMessage> Get(string path, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return _client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task Endpoints_require_a_token_by_default()
    {
        var response = await Get("/whoami", token: null);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task A_valid_token_identifies_the_user()
    {
        var customerId = Guid.NewGuid();

        var response = await Get("/whoami", _tokens.Customer(customerId));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        body.GetProperty("id").GetGuid().ShouldBe(customerId);
        body.GetProperty("staff").GetBoolean().ShouldBeFalse();
    }

    public static TheoryData<string> InvalidTokens()
    {
        var tokens = TestTokens.Instance;
        var userId = Guid.NewGuid();
        using var otherKey = RSA.Create(2048);
        return
        [
            tokens.Create(userId, ["customer"], signingKey: otherKey),
            tokens.Create(userId, ["customer"], expires: DateTimeOffset.UtcNow.AddMinutes(-5)),
            tokens.Create(userId, ["customer"], issuer: "someone-else"),
            tokens.Create(userId, ["customer"], audience: "another-api"),
            "not-a-jwt",
        ];
    }

    [Theory]
    [MemberData(nameof(InvalidTokens))]
    public async Task Forged_expired_or_misaddressed_tokens_are_rejected(string token)
    {
        (await Get("/whoami", token)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Role_policies_separate_customers_support_and_admins()
    {
        var customer = _tokens.Customer(Guid.NewGuid());

        (await Get("/admin-only", customer)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Get("/staff-only", customer)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Get("/staff-only", _tokens.Support())).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Get("/admin-only", _tokens.Support())).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Get("/admin-only", _tokens.Admin())).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Get("/staff-only", _tokens.Admin())).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Hub_connections_may_carry_the_token_in_the_query_string()
    {
        // Browsers can't set headers on WebSocket requests, so SignalR sends ?access_token=.
        var customerId = Guid.NewGuid();
        var token = _tokens.Customer(customerId);

        var hub = await Get($"/hubs/probe?access_token={token}", token: null);
        var api = await Get($"/api/probe?access_token={token}", token: null);

        hub.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await hub.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid().ShouldBe(customerId);
        api.StatusCode.ShouldBe(HttpStatusCode.Unauthorized); // only hubs accept it: tokens in URLs leak into logs
    }

    [Fact]
    public async Task Health_and_api_docs_stay_anonymous()
    {
        (await Get("/health", token: null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Get("/openapi/v1.json", token: null)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}

public sealed class CurrentUserTests
{
    [Fact]
    public void A_principal_from_a_validated_token_is_read_by_claims()
    {
        var id = Guid.NewGuid();
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new("sub", id.ToString()), new("role", "support")], authenticationType: "Bearer", nameType: "name", roleType: "role"));

        var user = new ClaimsCurrentUser(principal);

        user.IsAuthenticated.ShouldBeTrue();
        user.Id.ShouldBe(id);
        user.IsStaff().ShouldBeTrue();
    }

    [Fact]
    public void Without_an_http_request_the_user_is_anonymous()
    {
        var user = new HttpCurrentUser(new HttpContextAccessor());

        user.IsAuthenticated.ShouldBeFalse();
        user.Id.ShouldBeNull();
        user.IsStaff().ShouldBeFalse();
    }
}
