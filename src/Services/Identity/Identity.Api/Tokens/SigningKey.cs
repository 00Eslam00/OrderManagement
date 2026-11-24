using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace Identity.Api.Tokens;

/// <summary>
/// The RSA key that signs access tokens (RS256). Only the public half is ever published (JWKS), so services can
/// verify tokens without being able to mint them. The key id (<c>kid</c>) is derived from the public key, so
/// rotating keys gives new ids and verifiers pick the right one.
/// </summary>
public sealed class SigningKey : IDisposable
{
    private readonly RSA _rsa;

    private SigningKey(RSA rsa)
    {
        _rsa = rsa;
        KeyId = Base64UrlEncoder.Encode(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo()))[..16];

        Credentials = new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = KeyId }, SecurityAlgorithms.RsaSha256);

        var parameters = rsa.ExportParameters(includePrivateParameters: false);
        PublicSecurityKey = new RsaSecurityKey(parameters) { KeyId = KeyId };
        PublicJwk = new JsonWebKey
        {
            Kty = "RSA",
            Use = "sig",
            Alg = SecurityAlgorithms.RsaSha256,
            Kid = KeyId,
            N = Base64UrlEncoder.Encode(parameters.Modulus),
            E = Base64UrlEncoder.Encode(parameters.Exponent),
        };
    }

    public string KeyId { get; }

    public SigningCredentials Credentials { get; }

    public RsaSecurityKey PublicSecurityKey { get; }

    public JsonWebKey PublicJwk { get; }

    public static SigningKey FromPem(string privateKeyPem)
    {
        var rsa = RSA.Create();
        rsa.ImportFromPem(privateKeyPem);
        return new SigningKey(rsa);
    }

    /// <summary>Development convenience: reuse the key at <paramref name="path"/>, or create one there.</summary>
    public static SigningKey LoadOrCreate(string path)
    {
        if (File.Exists(path))
        {
            return FromPem(File.ReadAllText(path));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var rsa = RSA.Create(2048);
        File.WriteAllText(path, rsa.ExportPkcs8PrivateKeyPem());
        return new SigningKey(rsa);
    }

    public void Dispose() => _rsa.Dispose();
}
