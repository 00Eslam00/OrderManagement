using System.Security.Cryptography;
using Identity.Api.Tokens;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Identity.Tests;

public sealed class SigningKeyTests
{
    [Fact]
    public void Loads_a_configured_key_and_derives_a_stable_key_id()
    {
        using var rsa = RSA.Create(2048);
        var pem = rsa.ExportPkcs8PrivateKeyPem();

        var a = SigningKey.FromPem(pem);
        var b = SigningKey.FromPem(pem);

        a.KeyId.ShouldBe(b.KeyId);
        a.KeyId.Length.ShouldBe(16);
        a.Credentials.Algorithm.ShouldBe(SecurityAlgorithms.RsaSha256);
    }

    [Fact]
    public void Publishes_only_the_public_half_as_a_json_web_key()
    {
        using var rsa = RSA.Create(2048);
        var key = SigningKey.FromPem(rsa.ExportPkcs8PrivateKeyPem());

        var jwk = key.PublicJwk;

        (jwk.Kty, jwk.Use, jwk.Alg, jwk.Kid).ShouldBe(("RSA", "sig", "RS256", key.KeyId));
        jwk.N.ShouldNotBeNullOrEmpty();
        jwk.E.ShouldNotBeNullOrEmpty();
        jwk.D.ShouldBeNull(); // the private exponent never leaves the service
        jwk.HasPrivateKey.ShouldBeFalse();
    }

    [Fact]
    public void Creates_a_development_key_file_once_and_reuses_it()
    {
        var path = Path.Combine(Path.GetTempPath(), $"oms-test-{Guid.NewGuid():N}", "signing.pem");
        try
        {
            var first = SigningKey.LoadOrCreate(path);
            var second = SigningKey.LoadOrCreate(path);

            File.Exists(path).ShouldBeTrue();
            second.KeyId.ShouldBe(first.KeyId);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }
}

public sealed class AccessTokenTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 10, 0, 0, TimeSpan.Zero);

    private readonly SigningKey _key = SigningKey.FromPem(RSA.Create(2048).ExportPkcs8PrivateKeyPem());
    private readonly TokenIssuer _issuer;

    public AccessTokenTests() => _issuer = new TokenIssuer(
        _key,
        Options.Create(new TokenIssuerOptions { Issuer = "oms-identity", Audience = "oms-api", AccessTokenLifetime = TimeSpan.FromMinutes(15) }),
        new FakeTimeProvider(Now));

    [Fact]
    public async Task Access_tokens_carry_identity_and_roles_and_verify_with_the_public_key()
    {
        var userId = Guid.NewGuid();

        var (token, expiresAt) = _issuer.CreateAccessToken(userId, "ada@example.com", "Ada Lovelace", ["customer", "support"]);

        expiresAt.ShouldBe(Now.AddMinutes(15));
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = "oms-identity",
            ValidAudience = "oms-api",
            IssuerSigningKey = new JsonWebKey { Kty = "RSA", N = _key.PublicJwk.N, E = _key.PublicJwk.E, Kid = _key.KeyId },
            ValidateLifetime = false,
        });

        result.IsValid.ShouldBeTrue(result.Exception?.Message);
        var jwt = (JsonWebToken)result.SecurityToken;
        jwt.Subject.ShouldBe(userId.ToString());
        jwt.GetClaim("email").Value.ShouldBe("ada@example.com");
        jwt.GetClaim("name").Value.ShouldBe("Ada Lovelace");
        jwt.Claims.Where(c => c.Type == "role").Select(c => c.Value).ShouldBe(["customer", "support"]);
        jwt.Kid.ShouldBe(_key.KeyId);
        jwt.Id.ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public void Refresh_tokens_are_random_and_stored_only_as_hashes()
    {
        var a = TokenIssuer.CreateRefreshToken();
        var b = TokenIssuer.CreateRefreshToken();

        a.ShouldNotBe(b);
        a.Length.ShouldBeGreaterThanOrEqualTo(43); // 256 bits, base64url
        TokenIssuer.Hash(a).ShouldNotBe(a);
        TokenIssuer.Hash(a).ShouldBe(TokenIssuer.Hash(a));
        TokenIssuer.Hash(a).Length.ShouldBe(64);
    }
}
