using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Web;
using Identity.Api.Tokens;
using Microsoft.Extensions.Options;

namespace Identity.Api.Auth;

internal sealed record RegisterRequest(string Email, string Password, string FullName);

internal sealed record LoginRequest(string Email, string Password);

internal sealed record RefreshRequest(string RefreshToken);

internal sealed record AssignRoleRequest(string Role);

internal static class IdentityEndpoints
{
    private static readonly string[] SigningAlgorithms = ["RS256"];

    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/v1/auth").WithTags("Auth").AllowAnonymous();

        auth.MapPost("/register", async (RegisterRequest request, AuthService service) =>
                (await service.RegisterAsync(request.Email, request.Password, request.FullName))
                    .Match(id => Results.Created($"/api/v1/users/{id}", new { id })))
            .WithSummary("Create a customer account")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict);

        auth.MapPost("/login", async (LoginRequest request, AuthService service) =>
                (await service.LoginAsync(request.Email, request.Password)).Match(Results.Ok))
            .WithSummary("Exchange email and password for an access token and a refresh token")
            .Produces<TokenPair>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        auth.MapPost("/refresh", async (RefreshRequest request, AuthService service) =>
                (await service.RefreshAsync(request.RefreshToken)).Match(Results.Ok))
            .WithSummary("Rotate a refresh token for a new token pair (reuse revokes the session)")
            .Produces<TokenPair>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        auth.MapPost("/logout", async (RefreshRequest request, AuthService service) =>
            {
                await service.LogoutAsync(request.RefreshToken);
                return Results.NoContent();
            })
            .WithSummary("Revoke the session's refresh tokens");

        var users = app.MapGroup("/api/v1/users").WithTags("Users");

        users.MapGet("/me", async (ICurrentUser user, AuthService service) =>
                (await service.GetProfileAsync(user.Id!.Value)).Match(Results.Ok))
            .WithSummary("The signed-in user's profile and roles")
            .Produces<UserProfile>();

        users.MapPost("/{id:guid}/roles", async (Guid id, AssignRoleRequest request, AuthService service) =>
                (await service.AssignRoleAsync(id, request.Role)).Match(Results.NoContent))
            .RequireAuthorization(AuthorizationPolicies.Admin)
            .WithSummary("Grant a role (admin only); takes effect at the user's next login or refresh")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        // OIDC-style discovery so services can find and cache the signing keys (JwtBearer "Authority").
        app.MapGet("/.well-known/openid-configuration", (HttpRequest request, IOptions<TokenIssuerOptions> options) => Results.Ok(new Dictionary<string, object>
            {
                ["issuer"] = options.Value.Issuer,
                ["jwks_uri"] = $"{request.Scheme}://{request.Host}/.well-known/jwks.json",
                ["id_token_signing_alg_values_supported"] = SigningAlgorithms,
            }))
            .AllowAnonymous()
            .ExcludeFromDescription();

        app.MapGet("/.well-known/jwks.json", (SigningKey key) => Results.Ok(new
            {
                keys = new[]
                {
                    new { kty = key.PublicJwk.Kty, use = key.PublicJwk.Use, alg = key.PublicJwk.Alg, kid = key.PublicJwk.Kid, n = key.PublicJwk.N, e = key.PublicJwk.E },
                },
            }))
            .AllowAnonymous()
            .ExcludeFromDescription();

        return app;
    }
}
