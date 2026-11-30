using System.Net;
using kroet.ShareIt.Api.IntegrationTest.Infrastructure;

namespace kroet.ShareIt.Api.IntegrationTest.Endpoints;

/// <summary>
/// The metadata endpoint has its own per-IP budget: repeated limit polling
/// cannot consume package-open attempts, and opening a package does not
/// consume the metadata budget.
/// </summary>
[TestClass]
public sealed class MetadataRateLimitTests : ShareItApiTestBase
{
    protected override IReadOnlyDictionary<string, string?> Settings { get; } = new Dictionary<string, string?>
    {
        ["RateLimitSettings:MetadataPermitLimit"] = "1",
        ["RateLimitSettings:MetadataWindowMinutes"] = "15",
        ["RateLimitSettings:PackageReadPermitLimit"] = "3",
        ["RateLimitSettings:PackageReadWindowMinutes"] = "15"
    };

    [TestMethod]
    public async Task GetUploadLimits_HasAnIndependentPerIpBudget()
    {
        var (packageId, _) = await CreatePackageWithItemAsync(maxAccessCount: 1, timeToLiveHours: 6);

        var first = await Client.GetAsync("/api/v1/content/package/limits");
        Assert.AreEqual(HttpStatusCode.OK, first.StatusCode);

        var limited = await Client.GetAsync("/api/v1/content/package/limits");
        Assert.AreEqual(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.AreEqual("no-store", limited.Headers.CacheControl?.ToString());

        var open = await GetPackageAsync(packageId);
        Assert.AreEqual(HttpStatusCode.OK, open.StatusCode);
    }
}

/// <summary>
/// Owner list and delete share one per-remote-IP budget. The rate limiter
/// runs before authentication, so different self-registered accounts from the
/// same address cannot mint fresh partitions.
/// </summary>
[TestClass]
public sealed class OwnerRateLimitTests : ShareItApiTestBase
{
    protected override IReadOnlyDictionary<string, string?> Settings { get; } = new Dictionary<string, string?>
    {
        ["RateLimitSettings:OwnerPermitLimit"] = "2",
        ["RateLimitSettings:OwnerWindowMinutes"] = "1"
    };

    [TestMethod]
    public async Task ListAndDelete_ShareOneBudgetAcrossDifferentUsers()
    {
        var firstUser = Guid.NewGuid();
        var secondUser = Guid.NewGuid();

        var list = await ListPackagesAsync(userId: firstUser);
        Assert.AreEqual(HttpStatusCode.OK, list.StatusCode);

        var delete = await DeletePackageAsync(Guid.NewGuid(), userId: secondUser);
        Assert.AreEqual(HttpStatusCode.NotFound, delete.StatusCode);

        var limited = await ListPackagesAsync(userId: firstUser);
        Assert.AreEqual(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.IsNotNull(limited.Headers.RetryAfter);
    }
}
