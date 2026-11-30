using System.Net;
using kroet.ShareIt.Api.IntegrationTest.Infrastructure;

namespace kroet.ShareIt.Api.IntegrationTest.Endpoints;

/// <summary>
/// The logical storage quota rejects an upload before its body is streamed
/// when stored bytes plus the declared item size would exceed the configured
/// cap. It is deliberately best-effort: concurrent uploads may overshoot.
/// </summary>
[TestClass]
public sealed class StorageQuotaTests : ShareItApiTestBase
{
    private const int OneMb = 1024 * 1024;

    protected override IReadOnlyDictionary<string, string?> Settings { get; } = new Dictionary<string, string?>
    {
        ["UploadSettings:StorageQuotaMb"] = "1"
    };

    [TestMethod]
    public async Task Upload_AtTheExactQuota_SucceedsAndTheNextByteIsRejected()
    {
        var packageId = await CreatePackageAsync();

        var exact = await SendUploadItemAsync(packageId, "file", new byte[OneMb]);
        Assert.AreEqual(HttpStatusCode.OK, exact.StatusCode, await exact.Content.ReadAsStringAsync());

        var over = await SendUploadItemAsync(packageId, "file", [1]);
        Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, over.StatusCode);
        var problem = await ReadProblemAsync(over);
        Assert.AreEqual("Storage quota exceeded", problem.Title);
        Assert.AreEqual(1, (await GetDatabaseCountsAsync()).ContentCount);
        Assert.AreEqual(1, await CountStoredObjectsAsync());
    }

    [TestMethod]
    public async Task Upload_AboveAnEmptyQuota_Returns413WithoutStoringAnything()
    {
        var packageId = await CreatePackageAsync();

        var response = await SendUploadItemAsync(packageId, "file", new byte[OneMb + 1]);

        Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var problem = await ReadProblemAsync(response);
        Assert.AreEqual("Storage quota exceeded", problem.Title);
        Assert.AreEqual(0, (await GetDatabaseCountsAsync()).ContentCount);
        Assert.AreEqual(0, await CountStoredObjectsAsync());
    }

    [TestMethod]
    public async Task Upload_AfterAFailedUpload_DoesNotConsumeQuota()
    {
        var packageId = await CreatePackageAsync();

        // Declares the full quota but sends only half of it: the quota check
        // passes, and the transfer fails before a row is stored.
        var failed = await SendUploadItemAsync(
            packageId, "file", new byte[OneMb / 2], declaredSize: OneMb);
        Assert.AreEqual(HttpStatusCode.BadRequest, failed.StatusCode);

        var success = await SendUploadItemAsync(packageId, "file", new byte[OneMb]);
        Assert.AreEqual(HttpStatusCode.OK, success.StatusCode, await success.Content.ReadAsStringAsync());
        Assert.AreEqual(1, (await GetDatabaseCountsAsync()).ContentCount);
    }
}
