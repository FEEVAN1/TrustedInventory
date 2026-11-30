using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;
using TrustedInventory.Infrastructure;

namespace TrustedInventory.Api.Identity;

/// <summary>
/// Token keys of the in-house issuer (DEC-114, IDN-001), from secret configuration only: an RSA signing key (PKCS#8, base64) and a
/// 256-bit encryption key (base64) for authorization codes. Startup fails without them; there is no ephemeral fallback, so tokens
/// keep validating across restarts and every running instance signs with the same key.
/// </summary>
public sealed class IdentityKeys
{
    private IdentityKeys(RsaSecurityKey signing, RsaSecurityKey publicSigning, SymmetricSecurityKey encryption, Uri issuer)
    {
        Signing = signing;
        PublicSigning = publicSigning;
        Encryption = encryption;
        Issuer = issuer;
    }

    public RsaSecurityKey Signing { get; }

    /// <summary>The public half, for the API's own bearer and re-authentication checks.</summary>
    public RsaSecurityKey PublicSigning { get; }

    public SymmetricSecurityKey Encryption { get; }

    /// <summary>The issuer URL tokens carry in <c>iss</c>, with its trailing slash.</summary>
    public Uri Issuer { get; }

    public static IdentityKeys Load(IConfiguration config)
    {
        var issuer = new Uri(DependencyInjection.Required(config, "Identity:Issuer"), UriKind.Absolute);
        var rsa = RSA.Create();
        try
        {
            rsa.ImportPkcs8PrivateKey(Convert.FromBase64String(DependencyInjection.Required(config, "Identity:SigningKey")), out _);
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            throw new InvalidOperationException("Identity:SigningKey must be a base64 PKCS#8 RSA private key.", e);
        }
        if (rsa.KeySize < 2048)
            throw new InvalidOperationException("Identity:SigningKey must be an RSA key of at least 2048 bits.");
        var encryption = Convert.FromBase64String(DependencyInjection.Required(config, "Identity:EncryptionKey"));
        if (encryption.Length != 32)
            throw new InvalidOperationException("Identity:EncryptionKey must be 32 random bytes, base64.");

        // The key id is derived from the public key, so a rotated key gets a new id and old tokens name the key they need.
        var keyId = Base64UrlEncoder.Encode(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo()))[..16];
        var publicRsa = RSA.Create();
        publicRsa.ImportParameters(rsa.ExportParameters(false));
        return new IdentityKeys(
            new RsaSecurityKey(rsa) { KeyId = keyId },
            new RsaSecurityKey(publicRsa) { KeyId = keyId },
            new SymmetricSecurityKey(encryption),
            new Uri(issuer.AbsoluteUri.EndsWith('/') ? issuer.AbsoluteUri : issuer.AbsoluteUri + "/"));
    }
}
