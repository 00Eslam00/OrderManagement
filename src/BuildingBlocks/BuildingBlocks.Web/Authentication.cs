using System.Security.Claims;
using System.Security.Cryptography;
using BuildingBlocks.Application.Abstractions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace BuildingBlocks.Web;

/// <summary>
/// Bound from "Auth". Services trust tokens from the Identity service either by fetching its signing keys
/// (<see cref="Authority"/>, OIDC discovery + JWKS) or from a configured public key (<see cref="PublicKeyPem"/>,
/// used by tests and air-gapped setups).
/// </summary>
public sealed class AuthOptions
{
    public const string Section = "Auth";

    public string Issuer { get; set; } = "oms-identity";

    public string Audience { get; set; } = "oms-api";

    /// <summary>Base URL of the Identity service, e.g. http://localhost:5106.</summary>
    public string? Authority { get; set; }

    public string? PublicKeyPem { get; set; }

    public bool RequireHttpsMetadata { get; set; } = true;
}

public static class AuthorizationPolicies
{
    public const string Admin = "admin";
    public const string Staff = "staff";
}

/// <summary>Reads the caller from the validated JWT on the current request.</summary>
public sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private ClaimsPrincipal? Principal => accessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;

    public Guid? Id => Guid.TryParse(Principal?.FindFirstValue("sub"), out var id) ? id : null;

    public bool IsInRole(string role) => Principal?.IsInRole(role) == true;
}

internal static class AuthenticationSetup
{
    public static IServiceCollection AddServiceAuthentication(this IServiceCollection services)
    {
        services.AddOptions<AuthOptions>().BindConfiguration(AuthOptions.Section);

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

        // Configured lazily so hosts (and tests) can override settings after registration.
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<AuthOptions>>((jwt, auth) =>
            {
                var settings = auth.Value;
                jwt.MapInboundClaims = false; // keep "sub", "role" as issued
                jwt.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = settings.Issuer,
                    ValidAudience = settings.Audience,
                    NameClaimType = "name",
                    RoleClaimType = "role",
                    ClockSkew = TimeSpan.FromSeconds(30),
                };

                if (!string.IsNullOrWhiteSpace(settings.PublicKeyPem))
                {
                    var rsa = RSA.Create();
                    rsa.ImportFromPem(settings.PublicKeyPem);
                    jwt.TokenValidationParameters.IssuerSigningKey = new RsaSecurityKey(rsa);
                }
                else
                {
                    jwt.Authority = settings.Authority;
                    jwt.RequireHttpsMetadata = settings.RequireHttpsMetadata;
                }
            });

        // Secure by default: anything not explicitly anonymous needs a valid token.
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
            .AddPolicy(AuthorizationPolicies.Admin, p => p.RequireRole(Roles.Admin))
            .AddPolicy(AuthorizationPolicies.Staff, p => p.RequireRole(Roles.Admin, Roles.Support));

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, HttpCurrentUser>();
        return services;
    }
}
