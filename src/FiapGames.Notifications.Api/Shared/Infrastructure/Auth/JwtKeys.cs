using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace FiapGames.Shared.Infrastructure.Auth;

/// <summary>Loads the RSA keys the JWTs are signed and verified with. The key id is the start of the public key's SHA-256.</summary>
public static class JwtKeys
{
    public static RsaSecurityKey LoadPublic(string pem)
    {
        if (string.IsNullOrWhiteSpace(pem))
            throw new InvalidOperationException("Jwt:PublicKeyPem is required: the RSA public key used to validate tokens.");

        var rsa = RSA.Create();
        rsa.ImportFromPem(pem);
        return new RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = KeyIdOf(rsa) };
    }

    public static RsaSecurityKey LoadPrivate(string pem)
    {
        if (string.IsNullOrWhiteSpace(pem))
            throw new InvalidOperationException("Jwt:PrivateKeyPem is required to issue tokens (only users-api has it).");

        var rsa = RSA.Create();
        rsa.ImportFromPem(pem);
        return new RsaSecurityKey(rsa) { KeyId = KeyIdOf(rsa) };
    }

    private static string KeyIdOf(RSA rsa) =>
        Base64UrlEncoder.Encode(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo()))[..16];
}
