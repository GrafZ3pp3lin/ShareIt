using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;

namespace kroet.ShareIt.AuthTwin.Hosting;

/// <summary>The realm's ES384 (P-384) key, generated per run. Tokens from an earlier run don't verify.</summary>
internal sealed class SigningKey : IDisposable
{
    private readonly ECParameters _publicKey;

    public SigningKey()
    {
        _publicKey = Ecdsa.ExportParameters(includePrivateParameters: false);
    }

    public ECDsa Ecdsa { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP384);

    public string KeyId { get; } = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(16));

    public object ToJwk() => new
    {
        kid = KeyId,
        kty = "EC",
        alg = "ES384",
        use = "sig",
        crv = "P-384",
        x = WebEncoders.Base64UrlEncode(_publicKey.Q.X!),
        y = WebEncoders.Base64UrlEncode(_publicKey.Q.Y!),
    };

    public void Dispose() => Ecdsa.Dispose();
}
