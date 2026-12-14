using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using kroet.ShareIt.Api.Authentication;
using kroet.ShareIt.Api.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Tokens;

namespace kroet.ShareIt.Api.Test.Authentication;

/// <summary>
/// Unit tests for the DPoP proof validation (RFC 9449) performed on every
/// request that presents a DPoP-bound access token.
/// </summary>
[TestClass]
public sealed class DpopProofValidatorTests
{
    private const string AccessToken = "test-access-token";
    private const string TargetUri = "https://api.example.test/api/v1/content/package/1/upload";

    private static DpopProofValidator CreateValidator(
        DpopSettings? settings = null,
        TimeProvider? timeProvider = null) =>
        new(
            Options.Create(settings ?? new DpopSettings()),
            timeProvider ?? TimeProvider.System);

    private static HttpRequest CreateRequest(string method = "POST") =>
        new DefaultHttpContext
        {
            Request =
            {
                Scheme = "https",
                Host = new HostString("api.example.test"),
                Method = method,
                Path = "/api/v1/content/package/1/upload"
            }
        }.Request;

    private static (ECDsa Key, string PublicJwkJson) CreateKey()
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = key.ExportParameters(false);
        var jwk = new
        {
            kty = "EC",
            crv = "P-256",
            x = Base64UrlEncoder.Encode(parameters.Q.X),
            y = Base64UrlEncoder.Encode(parameters.Q.Y)
        };
        return (key, JsonSerializer.Serialize(jwk));
    }

    private static string JwkThumbprint(string publicJwkJson)
    {
        using var document = JsonDocument.Parse(publicJwkJson);
        var root = document.RootElement;
        var canonical = $$"""
            {"crv":"{{root.GetProperty("crv").GetString()}}","kty":"{{root.GetProperty("kty").GetString()}}","x":"{{root.GetProperty("x").GetString()}}","y":"{{root.GetProperty("y").GetString()}}"}
            """;
        return Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static string BuildProof(
        ECDsa key,
        string publicJwkJson,
        object payload,
        string alg = "ES256",
        string typ = "dpop+jwt")
    {
        // Real DPoP proofs embed the public key as a JWK object (not a string).
        var header = new Dictionary<string, object>
        {
            ["alg"] = alg,
            ["typ"] = typ,
            ["jwk"] = JsonSerializer.Deserialize<JsonElement>(publicJwkJson)
        };
        return BuildProofWithHeader(key, header, payload);
    }

    private static string BuildProofWithHeader(
        ECDsa key,
        Dictionary<string, object> header,
        object payload)
    {
        static string encode(object value) => Base64UrlEncoder.Encode(JsonSerializer.SerializeToUtf8Bytes(value));
        var signingInput = $"{encode(header)}.{encode(payload)}";
        var signature = Base64UrlEncoder.Encode(
            key.SignData(Encoding.UTF8.GetBytes(signingInput), HashAlgorithmName.SHA256));
        return $"{signingInput}.{signature}";
    }

    private static object BuildPayload(
        string method = "POST",
        string uri = TargetUri,
        string? accessToken = AccessToken,
        string? jti = null,
        long? iat = null)
    {
        return new
        {
            jti = jti ?? Guid.NewGuid().ToString(),
            htm = method,
            htu = uri,
            iat = iat ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ath = accessToken is null
                ? null
                : Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(accessToken)))
        };
    }

    private static string CnfClaim(string jkt) => $$"""{"jkt":"{{jkt}}"}""";

    private static Task<DpopValidationResult> ValidateAsync(
        DpopProofValidator validator,
        string? proof,
        string? cnfJson,
        HttpRequest? request = null) =>
        validator.ValidateAsync(proof, AccessToken, cnfJson, request ?? CreateRequest());

    [TestMethod]
    public void BuildsAChallengeWithoutControlOrNonAsciiCharacters()
    {
        // IdentityModel messages span several lines; Kestrel rejects such a header with a 500.
        var challenge = DpopProofValidator.BuildChallenge("invalid_token", "IDX10503: failed.\r\nKeys tried: ü\t.");

        Assert.AreEqual("DPoP, error=\"invalid_token\", error_description=\"IDX10503: failed.  Keys tried:   .\"", challenge);
    }

    [TestMethod]
    public void BuildsAChallengeWithEscapedErrorInformation()
    {
        var challenge = DpopProofValidator.BuildChallenge("invalid_dpop_proof", "The \"proof\" was replayed.\\");

        Assert.AreEqual(
            "DPoP, error=\"invalid_dpop_proof\", error_description=\"The \\\"proof\\\" was replayed.\\\\\"",
            challenge);
    }

    [TestMethod]
    public async Task AcceptsAValidProof()
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);
        var validator = CreateValidator();

        var result = await ValidateAsync(validator, BuildProof(key, jwk, BuildPayload()), CnfClaim(jkt));

        Assert.IsTrue(result.Succeeded, result.ErrorDescription);
    }

    [TestMethod]
    public async Task AcceptsAHtuWithTheDefaultPortSpelledOut()
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);
        var validator = CreateValidator();

        var result = await ValidateAsync(
            validator, BuildProof(key, jwk, BuildPayload(uri: "https://api.example.test:443/api/v1/content/package/1/upload")),
            CnfClaim(jkt));

        Assert.IsTrue(result.Succeeded, result.ErrorDescription);
    }

    [TestMethod]
    public async Task RejectsAMissingProof()
    {
        var jkt = JwkThumbprint(CreateKey().PublicJwkJson);

        var result = await ValidateAsync(CreateValidator(), null, CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("missing_dpop_proof", result.ErrorCode);
    }

    [TestMethod]
    public async Task RejectsAMalformedProof()
    {
        var jkt = JwkThumbprint(CreateKey().PublicJwkJson);

        var result = await ValidateAsync(CreateValidator(), "not-a-jwt", CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("invalid_dpop_proof", result.ErrorCode);
    }

    [TestMethod]
    public async Task RejectsAnotherHttpMethod()
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);

        var result = await ValidateAsync(
            CreateValidator(), BuildProof(key, jwk, BuildPayload(method: "GET")), CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("invalid_dpop_proof", result.ErrorCode);
    }

    [TestMethod]
    public async Task RejectsAnotherUri()
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);

        var result = await ValidateAsync(
            CreateValidator(), BuildProof(key, jwk, BuildPayload(uri: "https://other.example.test/api/v1/x")),
            CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("invalid_dpop_proof", result.ErrorCode);
    }

    [TestMethod]
    public async Task RejectsAStaleProof()
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);
        var stale = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 301;

        var result = await ValidateAsync(
            CreateValidator(), BuildProof(key, jwk, BuildPayload(iat: stale)), CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("invalid_dpop_proof", result.ErrorCode);
    }

    [TestMethod]
    public async Task RejectsAProofHashingAnotherAccessToken()
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);

        var result = await ValidateAsync(
            CreateValidator(), BuildProof(key, jwk, BuildPayload(accessToken: "another-token")), CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("invalid_dpop_proof", result.ErrorCode);
    }

    [TestMethod]
    public async Task RejectsAProofSignedByAnotherKey()
    {
        var (_, jwk) = CreateKey();
        var (otherKey, _) = CreateKey();
        var jkt = JwkThumbprint(jwk);

        var result = await ValidateAsync(
            CreateValidator(), BuildProof(otherKey, jwk, BuildPayload()), CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("invalid_dpop_proof", result.ErrorCode);
    }

    [TestMethod]
    public async Task RejectsAProofKeyThatDoesNotMatchTheTokenBinding()
    {
        // Proof and signature are consistent, but the token is bound to a
        // different key than the one proving possession.
        var (proofKey, proofJwk) = CreateKey();
        var (boundKey, boundJwk) = CreateKey();
        var proof = BuildProof(proofKey, boundJwk, BuildPayload());
        var proofJkt = JwkThumbprint(proofJwk);
        var boundJkt = JwkThumbprint(boundJwk);

        // The signature must verify against the proof's own embedded key, so the
        // proof embeds the bound key while being signed by the other key: the
        // signature check fails first; the thumbprint mismatch case is covered
        // by binding the proof to the wrong (bound) key below.
        var wrongSignature = await ValidateAsync(CreateValidator(), proof, CnfClaim(proofJkt));
        Assert.IsFalse(wrongSignature.Succeeded);

        var wrongBinding = await ValidateAsync(
            CreateValidator(), BuildProof(boundKey, boundJwk, BuildPayload()), CnfClaim(proofJkt));
        Assert.AreEqual("invalid_token_binding", wrongBinding.ErrorCode);
        Assert.AreNotEqual(proofJkt, boundJkt);
    }

    [TestMethod]
    public async Task RejectsAReplayedProof()
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);
        var validator = CreateValidator();
        var proof = BuildProof(key, jwk, BuildPayload(jti: "replayed-jti"));

        var first = await ValidateAsync(validator, proof, CnfClaim(jkt));
        var second = await ValidateAsync(validator, proof, CnfClaim(jkt));

        Assert.IsTrue(first.Succeeded, first.ErrorDescription);
        Assert.IsFalse(second.Succeeded);
        Assert.AreEqual("invalid_dpop_proof", second.ErrorCode);
    }

    [TestMethod]
    public async Task AcceptsAConcurrentlyReplayedProofOnlyOnce()
    {
        // TryAdd-based single-use enforcement must be atomic: concurrent
        // requests presenting the same proof cannot all be accepted.
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);
        var validator = CreateValidator();
        var proof = BuildProof(key, jwk, BuildPayload(jti: "raced-jti"));

        var results = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ => ValidateAsync(validator, proof, CnfClaim(jkt))));

        Assert.ContainsSingle(r => r.Succeeded, results);
        Assert.IsTrue(results.All(r => r.Succeeded || r.ErrorCode == "invalid_dpop_proof"));
    }

    [TestMethod]
    public async Task RejectsAnUnsignedProof()
    {
        var (_, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);

        // alg none: the JOSE header advertises no signature at all.
        var header = $$"""{"alg":"none","typ":"dpop+jwt","jwk":{{jwk}}}""";
        var payload = Base64UrlEncoder.Encode(JsonSerializer.SerializeToUtf8Bytes(BuildPayload()));
        var proof = $"{Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(header))}.{payload}.";

        var result = await ValidateAsync(CreateValidator(), proof, CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("invalid_dpop_proof", result.ErrorCode);
    }

    [TestMethod]
    public async Task RejectsASymmetricProofKey()
    {
        var (_, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);
        var octJwk = $$"""{"kty":"oct","k":"{{Base64UrlEncoder.Encode("symmetric-secret")}}"}""";
        using var proofKey = ECDsa.Create();
        var proof = BuildProof(proofKey, octJwk, BuildPayload(), alg: "HS256");

        var result = await ValidateAsync(CreateValidator(), proof, CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("invalid_dpop_proof", result.ErrorCode);
    }

    [TestMethod]
    public async Task RejectsAnRsaProofKey()
    {
        var (_, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);
        using var rsa = RSA.Create(2048);
        var parameters = rsa.ExportParameters(includePrivateParameters: false);
        var rsaJwk = JsonSerializer.Serialize(new
        {
            kty = "RSA",
            n = Base64UrlEncoder.Encode(parameters.Modulus),
            e = Base64UrlEncoder.Encode(parameters.Exponent)
        });
        using var proofKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var proof = BuildProof(proofKey, rsaJwk, BuildPayload());

        var result = await ValidateAsync(CreateValidator(), proof, CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("The DPoP proof key must be a P-256 EC key.", result.ErrorDescription);
    }

    [TestMethod]
    public async Task RejectsAnEcProofKeyOnAnotherCurve()
    {
        var (_, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var parameters = key.ExportParameters(includePrivateParameters: false);
        var p384Jwk = JsonSerializer.Serialize(new
        {
            kty = "EC",
            crv = "P-384",
            x = Base64UrlEncoder.Encode(parameters.Q.X),
            y = Base64UrlEncoder.Encode(parameters.Q.Y)
        });

        var result = await ValidateAsync(CreateValidator(), BuildProof(key, p384Jwk, BuildPayload()), CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("The DPoP proof key must be a P-256 EC key.", result.ErrorDescription);
    }

    [TestMethod]
    public async Task PlainBearerTokensPassWhenDpopIsNotRequired()
    {
        var result = await ValidateAsync(CreateValidator(new DpopSettings { Required = false }), null, cnfJson: null);

        Assert.IsTrue(result.Succeeded);
    }

    [TestMethod]
    public async Task PlainBearerTokensAreRejectedWhenDpopIsRequired()
    {
        var result = await ValidateAsync(CreateValidator(new DpopSettings { Required = true }), null, cnfJson: null);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("missing_token_binding", result.ErrorCode);
    }

    [TestMethod]
    public async Task DpopBoundTokensStillRequireProofsWhenDpopIsRequired()
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);
        var validator = CreateValidator(new DpopSettings { Required = true });

        var withoutProof = await ValidateAsync(validator, null, CnfClaim(jkt));
        var withProof = await ValidateAsync(validator, BuildProof(key, jwk, BuildPayload()), CnfClaim(jkt));

        Assert.IsFalse(withoutProof.Succeeded);
        Assert.AreEqual("missing_dpop_proof", withoutProof.ErrorCode);
        Assert.IsTrue(withProof.Succeeded, withProof.ErrorDescription);
    }

    [TestMethod]
    public async Task RejectsAProofWithoutTyp()
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);
        var header = new Dictionary<string, object>
        {
            ["alg"] = "ES256",
            ["jwk"] = JsonSerializer.Deserialize<JsonElement>(jwk)
        };

        var result = await ValidateAsync(
            CreateValidator(), BuildProofWithHeader(key, header, BuildPayload()), CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("invalid_dpop_proof", result.ErrorCode);
    }

    [TestMethod]
    [DataRow("JWT")]
    [DataRow("")]
    public async Task RejectsAnIncorrectTyp(string typ)
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);

        var result = await ValidateAsync(
            CreateValidator(), BuildProof(key, jwk, BuildPayload(), typ: typ), CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("invalid_dpop_proof", result.ErrorCode);
    }

    [TestMethod]
    public async Task RejectsAProofKeyWithPrivateMembers()
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);
        var parameters = key.ExportParameters(includePrivateParameters: true);
        var privateJwk = JsonSerializer.Serialize(new
        {
            kty = "EC",
            crv = "P-256",
            x = Base64UrlEncoder.Encode(parameters.Q.X),
            y = Base64UrlEncoder.Encode(parameters.Q.Y),
            d = Base64UrlEncoder.Encode(parameters.D)
        });
        var header = new Dictionary<string, object>
        {
            ["alg"] = "ES256",
            ["typ"] = "dpop+jwt",
            ["jwk"] = JsonSerializer.Deserialize<JsonElement>(privateJwk)
        };

        var result = await ValidateAsync(
            CreateValidator(), BuildProofWithHeader(key, header, BuildPayload()), CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("invalid_dpop_proof", result.ErrorCode);
    }

    [TestMethod]
    [DataRow("RS256")]
    [DataRow("ES384")]
    [DataRow("none")]
    public async Task RejectsAProofWithAnotherAlgorithm(string alg)
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);

        var result = await ValidateAsync(
            CreateValidator(), BuildProof(key, jwk, BuildPayload(), alg: alg), CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("invalid_dpop_proof", result.ErrorCode);
    }

    [TestMethod]
    public async Task RejectsAProofMoreThanSixtySecondsInTheFuture()
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var validator = CreateValidator(timeProvider: fakeTime);

        var result = await ValidateAsync(
            validator,
            BuildProof(key, jwk, BuildPayload(iat: fakeTime.GetUtcNow().ToUnixTimeSeconds() + 61)),
            CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("invalid_dpop_proof", result.ErrorCode);
    }

    [TestMethod]
    public async Task AcceptsAProofWithinTheFutureAllowance()
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var validator = CreateValidator(timeProvider: fakeTime);

        var result = await ValidateAsync(
            validator,
            BuildProof(key, jwk, BuildPayload(iat: fakeTime.GetUtcNow().ToUnixTimeSeconds() + 60)),
            CnfClaim(jkt));

        Assert.IsTrue(result.Succeeded, result.ErrorDescription);
    }

    [TestMethod]
    public async Task RejectsAnOverlongJti()
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);

        var result = await ValidateAsync(
            CreateValidator(), BuildProof(key, jwk, BuildPayload(jti: new string('a', 129))), CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("invalid_dpop_proof", result.ErrorCode);
    }

    [TestMethod]
    public async Task AcceptsTheSameJtiAfterTheReplayEntryHasExpired()
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var validator = CreateValidator(new DpopSettings { ProofMaxAgeSeconds = 300 }, fakeTime);
        var payload = BuildPayload(jti: "expiring-jti", iat: fakeTime.GetUtcNow().ToUnixTimeSeconds());
        var proof = BuildProof(key, jwk, payload);

        var first = await ValidateAsync(validator, proof, CnfClaim(jkt));
        Assert.IsTrue(first.Succeeded, first.ErrorDescription);

        // Still inside the remembered window (max age + future allowance + 1 s).
        fakeTime.Advance(TimeSpan.FromSeconds(300));
        var replay = await ValidateAsync(validator, proof, CnfClaim(jkt));
        Assert.IsFalse(replay.Succeeded);

        // Acceptance time + max age + future allowance + one second has passed.
        fakeTime.Advance(TimeSpan.FromSeconds(62));
        var afterExpiry = await ValidateAsync(
            validator,
            BuildProof(key, jwk, BuildPayload(jti: "expiring-jti", iat: fakeTime.GetUtcNow().ToUnixTimeSeconds())),
            CnfClaim(jkt));
        Assert.IsTrue(afterExpiry.Succeeded, afterExpiry.ErrorDescription);
    }

    [TestMethod]
    public async Task SweepsExpiredReplayEntriesEverySixtyFourAcceptedProofs()
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var validator = CreateValidator(new DpopSettings { ProofMaxAgeSeconds = 300 }, fakeTime);
        var cache = ReplayCache(validator);
        cache["expired-entry"] = fakeTime.GetUtcNow().AddSeconds(-1);

        for (var i = 0; i < 63; i++)
        {
            var iat = fakeTime.GetUtcNow().ToUnixTimeSeconds();
            var result = await ValidateAsync(
                validator,
                BuildProof(key, jwk, BuildPayload(jti: $"sweep-{i}", iat: iat)),
                CnfClaim(jkt));
            Assert.IsTrue(result.Succeeded, result.ErrorDescription);
        }

        Assert.IsTrue(cache.ContainsKey("expired-entry"), "The sweep must not run on every request.");

        var last = await ValidateAsync(
            validator,
            BuildProof(key, jwk, BuildPayload(
                jti: "sweep-63",
                iat: fakeTime.GetUtcNow().ToUnixTimeSeconds())),
            CnfClaim(jkt));

        Assert.IsTrue(last.Succeeded, last.ErrorDescription);
        Assert.IsFalse(cache.ContainsKey("expired-entry"));
    }

    [TestMethod]
    public async Task RejectsNewProofsWhenTheReplayCacheRemainsFull()
    {
        var (key, jwk) = CreateKey();
        var jkt = JwkThumbprint(jwk);
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var validator = CreateValidator(new DpopSettings { ProofMaxAgeSeconds = 300 }, fakeTime);
        var cache = ReplayCache(validator);
        for (var i = 0; i < 10_000; i++)
        {
            cache[$"future-{i}"] = fakeTime.GetUtcNow().AddHours(1);
        }

        var result = await ValidateAsync(
            validator,
            BuildProof(key, jwk, BuildPayload(
                jti: "new-proof-with-full-cache",
                iat: fakeTime.GetUtcNow().ToUnixTimeSeconds())),
            CnfClaim(jkt));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("invalid_dpop_proof", result.ErrorCode);
    }

    [TestMethod]
    public void DpopSettingsValidator_RequiresAPositiveProofAge()
    {
        Assert.IsFalse(new DpopSettingsValidator().Validate(new DpopSettings { ProofMaxAgeSeconds = 0 }).IsValid);
        Assert.IsTrue(new DpopSettingsValidator().Validate(new DpopSettings { ProofMaxAgeSeconds = 300 }).IsValid);
    }

    private static ConcurrentDictionary<string, DateTimeOffset> ReplayCache(DpopProofValidator validator)
        => (ConcurrentDictionary<string, DateTimeOffset>)typeof(DpopProofValidator)
            .GetField("_replayCache", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(validator)!;
}
