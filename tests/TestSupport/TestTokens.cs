using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace TestSupport;

/// <summary>
/// Mints JWTs exactly like the Identity service does (RS256, same issuer, audience and claim names), signed with a
/// throwaway key. Services under test are configured with <see cref="ServiceSettings"/> so they trust it.
/// </summary>
public sealed class TestTokens
{
    public const string Issuer = "oms-identity";
    public const string Audience = "oms-api";

    private static readonly Lazy<TestTokens> Shared = new(() => new TestTokens());

    private readonly RSA _key = RSA.Create(2048);

    // Own provider cache for signing. The process-wide CryptoProviderFactory.Default can dispose cached providers
    // (and with them this shared RSA instance) while parallel test hosts come and go.
    private readonly CryptoProviderFactory _signing = new();

    private TestTokens()
    {
        // Exported once, before any signing, so readers never touch the live key.
        PublicKeyPem = _key.ExportSubjectPublicKeyInfoPem();
        PrivateKeyPem = _key.ExportPkcs8PrivateKeyPem();
    }

    public static TestTokens Instance => Shared.Value;

    public string PublicKeyPem { get; }

    public string PrivateKeyPem { get; }

    /// <summary>Settings that make a service trust these tokens.</summary>
    public IReadOnlyDictionary<string, string?> ServiceSettings => new Dictionary<string, string?>
    {
        ["Auth:Issuer"] = Issuer,
        ["Auth:Audience"] = Audience,
        ["Auth:PublicKeyPem"] = PublicKeyPem,
    };

    public string Customer(Guid customerId) => Create(customerId, ["customer"]);

    public string Support(Guid? userId = null) => Create(userId ?? Guid.NewGuid(), ["support"]);

    public string Admin(Guid? userId = null) => Create(userId ?? Guid.NewGuid(), ["admin"]);

    public string Create(
        Guid userId,
        IEnumerable<string> roles,
        DateTimeOffset? expires = null,
        string issuer = Issuer,
        string audience = Audience,
        RSA? signingKey = null)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new(JwtRegisteredClaimNames.Email, $"{userId:N}@test.local"),
            new(JwtRegisteredClaimNames.Name, "Test User"),
        };
        claims.AddRange(roles.Select(r => new Claim("role", r)));

        var expiry = expires ?? DateTimeOffset.UtcNow.AddMinutes(15);
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Subject = new ClaimsIdentity(claims),
            NotBefore = expiry.AddMinutes(-30).UtcDateTime,
            IssuedAt = expiry.AddMinutes(-30).UtcDateTime,
            Expires = expiry.UtcDateTime,
            SigningCredentials = new SigningCredentials(
                new RsaSecurityKey(signingKey ?? _key) { CryptoProviderFactory = _signing }, SecurityAlgorithms.RsaSha256),
        });
    }
}
