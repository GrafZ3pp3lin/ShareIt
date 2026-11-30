using System.Buffers.Text;
using System.Text.RegularExpressions;
using kroet.ShareIt.Api.Content;

namespace kroet.ShareIt.Api.Test.Content;

/// <summary>
/// Stored unlock verifiers are hashes, not bearer values: a database leak must
/// not hand out a working proof. The hash-as-proof and oversized-input cases
/// fail before any large allocation.
/// </summary>
[TestClass]
public sealed class UnlockProofTests
{
    private static string Verifier(byte fill = 1)
        => Base64Url.EncodeToString(Enumerable.Repeat(fill, UnlockProof.VerifierLength).ToArray());

    [TestMethod]
    public void Hash_ProducesAStableLowercaseSha256Value()
    {
        var verifier = Verifier();

        var hash = UnlockProof.Hash(verifier);

        Assert.IsTrue(Regex.IsMatch(hash, "^sha256:[0-9a-f]{64}$"), hash);
        Assert.AreEqual(hash, UnlockProof.Hash(verifier));
        Assert.AreNotEqual(verifier, hash);
    }

    [TestMethod]
    public void Matches_AcceptsTheOriginalProofAndRejectsAnother()
    {
        var verifier = Verifier();
        var hash = UnlockProof.Hash(verifier);

        Assert.IsTrue(UnlockProof.Matches(hash, verifier));
        Assert.IsFalse(UnlockProof.Matches(hash, Verifier(2)));
    }

    [TestMethod]
    public void Matches_RejectsTheStoredHashAsAProof()
    {
        var verifier = Verifier();
        var hash = UnlockProof.Hash(verifier);

        Assert.IsFalse(UnlockProof.Matches(hash, hash));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("1")]
    [DataRow("sha256:")]
    [DataRow("sha256:not-hex")]
    [DataRow("SHA256:0000000000000000000000000000000000000000000000000000000000000000")]
    [DataRow("sha256:00000000000000000000000000000000000000000000000000000000000000000")]
    public void Matches_WhenTheStoredValueIsMalformed_FailsClosed(string? storedHash)
    {
        Assert.IsFalse(UnlockProof.Matches(storedHash, Verifier()));
    }

    [TestMethod]
    public void MatchesRaw_ComparesTheCodeModeCreationValues()
    {
        var verifier = Verifier();

        Assert.IsTrue(UnlockProof.MatchesRaw(verifier, verifier));
        Assert.IsFalse(UnlockProof.MatchesRaw(verifier, Verifier(2)));
        Assert.IsFalse(UnlockProof.MatchesRaw(verifier, null));
    }

    [TestMethod]
    public void TryValidateVerifier_RejectsValuesLongerThanTheAcceptedEncoding()
    {
        var tooLong = new string('A', UnlockProof.MaxEncodedVerifierLength + 1);

        Assert.IsFalse(UnlockProof.TryValidateVerifier(tooLong, out var bytes));
        Assert.IsEmpty(bytes);
    }

    [TestMethod]
    public void TryValidateVerifier_RejectsAValueThatDecodesToAnotherLength()
    {
        var sixteenBytes = Base64Url.EncodeToString(new byte[16]);

        Assert.IsFalse(UnlockProof.TryValidateVerifier(sixteenBytes, out _));
    }

    [TestMethod]
    public void Hash_RejectsAnInvalidVerifierWithoutAllocating()
    {
        Assert.ThrowsExactly<ArgumentException>(() => UnlockProof.Hash("not-base64url!"));
    }
}
