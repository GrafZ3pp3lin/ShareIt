using System.Security.Cryptography;
using System.Text;

namespace kroet.ShareIt.Api.Content;

/// <summary>
/// Validation helpers for the package unlock verifier and the proof header.
/// Stored values are a SHA-256 hash of the verifier bytes; comparisons are
/// constant time and neither raw proofs nor hashes may ever be logged.
/// </summary>
internal static class UnlockProof
{
    /// <summary>
    /// HMAC-SHA256 produces a 32-byte verifier.
    /// </summary>
    public const int VerifierLength = 32;

    /// <summary>
    /// An unpadded base64url encoding of <see cref="VerifierLength"/> bytes is
    /// 43 characters. Reject longer input before allocating a decode buffer.
    /// </summary>
    public const int MaxEncodedVerifierLength = 43;

    /// <summary>
    /// Prefix of the only stored unlock-verifier format.
    /// </summary>
    public const string HashPrefix = "sha256:";

    private const int HashPrefixLength = 7;
    private const int HashHexLength = VerifierLength * 2;
    private const int StoredHashLength = HashPrefixLength + HashHexLength;

    /// <summary>
    /// Upper bound for the opaque per-item metadata blob (name + MIME type).
    /// </summary>
    public const int MaxMetaBytes = 4 * 1024;

    /// <summary>
    /// True when <paramref name="verifier"/> is a base64url string encoding
    /// exactly 32 bytes.
    /// </summary>
    public static bool TryValidateVerifier(string? verifier, out byte[] bytes)
    {
        bytes = [];
        return verifier is { Length: <= MaxEncodedVerifierLength }
               && Base64UrlText.TryDecode(verifier, out bytes)
               && bytes.Length == VerifierLength;
    }

    /// <summary>
    /// Hashes a new verifier for storage:
    /// <c>sha256:</c> followed by lowercase hex of SHA-256 over the decoded
    /// 32 verifier bytes.
    /// </summary>
    public static string Hash(string verifier)
    {
        if (!TryValidateVerifier(verifier, out var bytes))
        {
            throw new ArgumentException("The unlock verifier must be base64url of exactly 32 bytes.", nameof(verifier));
        }

        return HashPrefix + Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    /// <summary>
    /// Constant-time comparison of a stored verifier hash with the request
    /// proof. Only the <c>sha256:&lt;64 lowercase hex&gt;</c> format is
    /// accepted; malformed stored values fail closed without throwing.
    /// </summary>
    public static bool Matches(string? storedHash, string? providedProof)
    {
        if (!TryParseStoredHash(storedHash, out var stored))
        {
            return false;
        }

        if (!TryValidateVerifier(providedProof, out var provided))
        {
            return false;
        }

        var providedHash = SHA256.HashData(provided);
        return CryptographicOperations.FixedTimeEquals(stored, providedHash);
    }

    /// <summary>
    /// Constant-time comparison of two raw verifier values. This exists only
    /// for the code-mode creation pre-check, where both the request verifier
    /// and <c>X-Unlock-Proof</c> are still raw. Stored package values must use
    /// <see cref="Matches"/>.
    /// </summary>
    public static bool MatchesRaw(string? expected, string? provided)
    {
        if (!TryValidateVerifier(expected, out var expectedBytes))
        {
            return false;
        }

        return TryValidateVerifier(provided, out var providedBytes)
               && CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    private static bool TryParseStoredHash(string? storedHash, out byte[] hash)
    {
        hash = [];

        if (storedHash is not { Length: StoredHashLength }
            || !storedHash.StartsWith(HashPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var hex = storedHash.AsSpan(HashPrefixLength);
        var bytes = new byte[VerifierLength];
        for (var i = 0; i < bytes.Length; i++)
        {
            var high = HexValue(hex[i * 2]);
            var low = HexValue(hex[i * 2 + 1]);
            if (high < 0 || low < 0)
            {
                return false;
            }

            bytes[i] = (byte)((high << 4) | low);
        }

        hash = bytes;
        return true;
    }

    private static int HexValue(char character)
        => character switch
        {
            >= '0' and <= '9' => character - '0',
            >= 'a' and <= 'f' => character - 'a' + 10,
            _ => -1
        };
}
