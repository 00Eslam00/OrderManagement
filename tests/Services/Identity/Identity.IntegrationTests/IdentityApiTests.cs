using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Identity.IntegrationTests;

public sealed class IdentityApiTests(IdentityApiFactory factory)
{
    private const string Password = "Str0ng_Passw0rd!";

    private readonly HttpClient _client = factory.CreateClient();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Tokens(string AccessToken, DateTimeOffset AccessTokenExpiresAt, string RefreshToken, DateTimeOffset RefreshTokenExpiresAt);

    private static string NewEmail() => $"user-{Guid.NewGuid():N}@example.com";

    private async Task<Guid> Register(string email, string password = Password)
    {
        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", new { email, password, fullName = "Ada Lovelace" }, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> Login(string email, string password) =>
        _client.PostAsJsonAsync("/api/v1/auth/login", new { email, password }, Ct);

    private async Task<Tokens> LoginOk(string email, string password = Password)
    {
        var response = await Login(email, password);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<Tokens>(Ct))!;
    }

    private Task<HttpResponseMessage> Refresh(string refreshToken) =>
        _client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken }, Ct);

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, string accessToken, object? body = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return await _client.SendAsync(request, Ct);
    }

    private static async Task<string?> Code(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();

    [Fact]
    public async Task A_registered_customer_can_log_in_and_see_their_profile()
    {
        var email = NewEmail();
        var id = await Register(email);

        var tokens = await LoginOk(email);
        var me = await Send(HttpMethod.Get, "/api/v1/users/me", tokens.AccessToken);

        me.StatusCode.ShouldBe(HttpStatusCode.OK);
        var profile = await me.Content.ReadFromJsonAsync<JsonElement>(Ct);
        profile.GetProperty("id").GetGuid().ShouldBe(id);
        profile.GetProperty("email").GetString().ShouldBe(email);
        profile.GetProperty("roles").EnumerateArray().Select(r => r.GetString()).ShouldBe(["customer"]);
        tokens.AccessTokenExpiresAt.ShouldBeInRange(DateTimeOffset.UtcNow.AddMinutes(14), DateTimeOffset.UtcNow.AddMinutes(16));
    }

    [Fact]
    public async Task The_same_email_cannot_register_twice()
    {
        var email = NewEmail();
        await Register(email);

        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", new { email = email.ToUpperInvariant(), password = Password, fullName = "Copy" }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Code(response)).ShouldBe("Identity.DuplicateEmail");
    }

    [Fact]
    public async Task Weak_passwords_are_rejected_with_reasons()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/auth/register", new { email = NewEmail(), password = "short", fullName = "Weak" }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
        errors.TryGetProperty("Password", out var reasons).ShouldBeTrue();
        reasons.GetArrayLength().ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Wrong_passwords_are_rejected_without_revealing_whether_the_account_exists()
    {
        var email = NewEmail();
        await Register(email);

        var wrongPassword = await Login(email, "Wr0ng_Passw0rd!");
        var unknownUser = await Login(NewEmail(), Password);

        wrongPassword.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        unknownUser.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await Code(wrongPassword)).ShouldBe("Identity.InvalidCredentials");
        (await Code(unknownUser)).ShouldBe("Identity.InvalidCredentials");
    }

    [Fact]
    public async Task Five_failed_logins_lock_the_account()
    {
        var email = NewEmail();
        await Register(email);

        for (var i = 0; i < 5; i++)
        {
            await Login(email, "Wr0ng_Passw0rd!");
        }

        var response = await Login(email, Password); // even the right password is refused while locked

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Code(response)).ShouldBe("Identity.LockedOut");
    }

    [Fact]
    public async Task Refreshing_rotates_the_refresh_token()
    {
        var email = NewEmail();
        await Register(email);
        var first = await LoginOk(email);

        var response = await Refresh(first.RefreshToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var second = (await response.Content.ReadFromJsonAsync<Tokens>(Ct))!;
        second.RefreshToken.ShouldNotBe(first.RefreshToken);
        (await Send(HttpMethod.Get, "/api/v1/users/me", second.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Reusing_a_rotated_refresh_token_revokes_the_whole_family()
    {
        var email = NewEmail();
        await Register(email);
        var stolen = await LoginOk(email);
        var legitimate = (await (await Refresh(stolen.RefreshToken)).Content.ReadFromJsonAsync<Tokens>(Ct))!;

        // An attacker replays the old token...
        var replay = await Refresh(stolen.RefreshToken);
        replay.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await Code(replay)).ShouldBe("Identity.RefreshTokenReused");

        // ...so the newest token in the family is revoked too; the user must log in again.
        var afterwards = await Refresh(legitimate.RefreshToken);
        afterwards.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Logging_out_revokes_the_refresh_token()
    {
        var email = NewEmail();
        await Register(email);
        var tokens = await LoginOk(email);

        (await _client.PostAsJsonAsync("/api/v1/auth/logout", new { refreshToken = tokens.RefreshToken }, Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await Refresh(tokens.RefreshToken)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Garbage_refresh_tokens_are_rejected()
    {
        var response = await Refresh("not-a-real-token");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await Code(response)).ShouldBe("Identity.InvalidRefreshToken");
    }

    [Fact]
    public async Task The_profile_requires_a_token()
    {
        (await _client.GetAsync("/api/v1/users/me", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Other_services_can_verify_tokens_using_only_the_published_keys()
    {
        var email = NewEmail();
        await Register(email);
        var tokens = await LoginOk(email);

        var discovery = await _client.GetFromJsonAsync<JsonElement>("/.well-known/openid-configuration", Ct);
        discovery.GetProperty("issuer").GetString().ShouldBe("oms-identity");
        var jwksUri = new Uri(discovery.GetProperty("jwks_uri").GetString()!);
        var jwks = new JsonWebKeySet(await _client.GetStringAsync(jwksUri.PathAndQuery, Ct));

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(tokens.AccessToken, new TokenValidationParameters
        {
            ValidIssuer = "oms-identity",
            ValidAudience = "oms-api",
            IssuerSigningKeys = jwks.GetSigningKeys(),
        });

        result.IsValid.ShouldBeTrue(result.Exception?.Message);
        jwks.Keys.ShouldAllBe(k => !k.HasPrivateKey);
    }

    [Fact]
    public async Task Admins_can_grant_roles_and_customers_cannot()
    {
        var email = NewEmail();
        var userId = await Register(email);
        var customer = await LoginOk(email);
        var admin = await LoginOk(IdentityApiFactory.AdminEmail, IdentityApiFactory.AdminPassword);

        (await Send(HttpMethod.Post, $"/api/v1/users/{userId}/roles", customer.AccessToken, new { role = "support" }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Send(HttpMethod.Post, $"/api/v1/users/{userId}/roles", admin.AccessToken, new { role = "pirate" }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Send(HttpMethod.Post, $"/api/v1/users/{userId}/roles", admin.AccessToken, new { role = "support" }))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Roles live in the token, so they apply from the next login (or refresh).
        var promoted = await LoginOk(email);
        var me = await (await Send(HttpMethod.Get, "/api/v1/users/me", promoted.AccessToken)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()).ShouldBe(["customer", "support"], ignoreOrder: true);
    }
}
