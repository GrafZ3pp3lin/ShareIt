using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Amazon.S3;
using Amazon.S3.Model;
using Dapper;
using kroet.ShareIt.Api.Content.Dtos;
using kroet.ShareIt.Api.Services.Cleanup;
using kroet.ShareIt.Api.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace kroet.ShareIt.Api.IntegrationTest.Infrastructure;

/// <summary>
/// Shared plumbing for endpoint tests. Every test method gets a fresh API
/// instance backed by the real Postgres and RustFS containers, with the
/// database reset and a unique S3 bucket per test so tests are isolated.
/// </summary>
public abstract class ShareItApiTestBase
{
    protected static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected static readonly byte[] SmallItemBytes = "hello world"u8.ToArray();

    /// <summary>
    /// A multi-megabyte item, exercised through the access-session download
    /// path (nothing is ever inlined).
    /// </summary>
    protected static readonly byte[] LargeItemBytes = new byte[20 * 1024];

    private ShareItApiFactory _factory = null!;
    private AmazonS3Client _s3Client = null!;
    private readonly Dictionary<Guid, string> _uploadTokens = [];

    protected HttpClient Client { get; private set; } = null!;

    protected string BucketName { get; private set; } = null!;

    protected FakeTimeProvider TimeProvider { get; private set; } = null!;

    protected static PostgresIntegrationDatabase Database => EndpointTestStorage.Database;

    protected AmazonS3Client S3Client => _s3Client;

    protected IServiceProvider Services => _factory.Services;

    /// <summary>
    /// Configuration overrides applied on top of the application defaults.
    /// </summary>
    protected virtual IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>();

    /// <summary>
    /// Optional service overrides applied after the real storage registrations.
    /// </summary>
    protected virtual Action<IServiceCollection>? ConfigureTestServices => null;

    [TestInitialize]
    public async Task StartApplication()
    {
        await EndpointTestStorage.EnsureStartedAsync();
        await EndpointTestStorage.ResetDatabaseAsync();

        BucketName = $"shareit-e2e-{Guid.NewGuid():N}";
        TimeProvider = new FakeTimeProvider(DateTimeOffset.UtcNow);

        var settings = new Dictionary<string, string?>(Settings)
        {
            ["ContentStorage:PostgreSqlDb:ConnectionString"] = Database.ConnectionString,
            ["ContentStorage:PostgreSqlDb:AutoInitializeSchema"] = "false",
            ["BlobStorage:S3:AccessKeyId"] = RustFsContainer.AccessKeyId,
            ["BlobStorage:S3:SecretAccessKey"] = RustFsContainer.SecretAccessKey,
            ["BlobStorage:S3:ServiceUrl"] = EndpointTestStorage.RustFs.ServiceUrl,
            ["BlobStorage:S3:BucketName"] = BucketName
        };

        _factory = new ShareItApiFactory(
            settings,
            useInMemoryStorage: false,
            configureTestServices: services =>
            {
                services.AddSingleton<TimeProvider>(TimeProvider);
                ConfigureTestServices?.Invoke(services);
            });

        Client = _factory.CreateClient();
        _s3Client = EndpointTestStorage.RustFs.CreateClient();
    }

    [TestCleanup]
    public void StopApplication()
    {
        Client?.Dispose();
        _factory?.Dispose();
        _s3Client?.Dispose();
    }

    /// <summary>
    /// JSON body for POST /package. Every package carries a lifetime; there is
    /// no "no expiration" option anymore.
    /// </summary>
    protected static CreatePackageRequest PackageRequest(
        Guid? packageId = null,
        int? maxAccessCount = 1,
        int timeToLiveHours = 1,
        string? unlockVerifier = null,
        bool useShortCode = false)
        => new()
        {
            Id = packageId ?? Guid.NewGuid(),
            UnlockVerifier = unlockVerifier,
            UseShortCode = useShortCode,
            MaxAccessCount = maxAccessCount,
            TimeToLiveHours = timeToLiveHours
        };

    /// <summary>
    /// Sends a JSON POST to the package creation endpoint.
    /// </summary>
    protected Task<HttpResponseMessage> SendCreatePackageAsync(
        Guid? packageId = null,
        int? maxAccessCount = 1,
        Guid? userId = null,
        int? timeToLiveHours = 1,
        string? unlockVerifier = null,
        bool useShortCode = false,
        string? uploadToken = null)
        => SendCreatePackageAsync(
            PackageRequest(packageId, maxAccessCount, timeToLiveHours ?? 0, unlockVerifier, useShortCode),
            userId,
            unlockVerifier,
            uploadToken);

    protected async Task<HttpResponseMessage> SendCreatePackageAsync(
        CreatePackageRequest request,
        Guid? userId = null,
        string? unlockProof = null,
        string? uploadToken = null)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/v1/content/package")
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        AddIdentity(message, userId);
        if (unlockProof is not null)
        {
            message.Headers.Add("X-Unlock-Proof", unlockProof);
        }
        if (uploadToken is not null)
        {
            message.Headers.Add("X-Upload-Token", uploadToken);
        }

        return await Client.SendAsync(message);
    }

    /// <summary>
    /// Creates a package via POST /package and asserts it succeeded.
    /// Returns the created package ID.
    /// </summary>
    protected async Task<Guid> CreatePackageAsync(
        Guid? packageId = null,
        int? maxAccessCount = 1,
        Guid? userId = null,
        int? timeToLiveHours = 1,
        string? unlockVerifier = null)
        => (await CreatePackageOwnerAsync(
            packageId, maxAccessCount, userId, timeToLiveHours, unlockVerifier)).Id;

    /// <summary>
    /// Creates a package and returns the owner response. The package starts
    /// without a short code because code access is opt-in. The returned upload
    /// token is remembered for later item uploads.
    /// </summary>
    protected async Task<ContentPackageOwnerResponse> CreatePackageOwnerAsync(
        Guid? packageId = null,
        int? maxAccessCount = 1,
        Guid? userId = null,
        int? timeToLiveHours = 1,
        string? unlockVerifier = null)
    {
        var response = await SendCreatePackageAsync(
            packageId, maxAccessCount, userId, timeToLiveHours, unlockVerifier);
        var body = await response.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, body);

        var owner = await ReadJsonAsync<ContentPackageOwnerResponse>(response);
        RememberUploadToken(owner);
        return owner;
    }

    /// <summary>
    /// Creates a package and uploads one item into it.
    /// </summary>
    protected async Task<(Guid PackageId, Guid ContentId)> CreatePackageWithItemAsync(
        string kind = "file",
        byte[]? bytes = null,
        string meta = "bWV0YQ",
        Guid? packageId = null,
        Guid? contentId = null,
        int? maxAccessCount = 1,
        Guid? userId = null,
        int? timeToLiveHours = 1,
        string? unlockVerifier = null)
    {
        var createdPackageId = await CreatePackageAsync(
            packageId, maxAccessCount, userId, timeToLiveHours, unlockVerifier);

        var createdContentId = contentId ?? Guid.NewGuid();
        var response = await SendUploadItemAsync(
            createdPackageId, kind, bytes ?? SmallItemBytes, meta, createdContentId, userId);
        var body = await response.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, body);

        return (createdPackageId, createdContentId);
    }

    /// <summary>
    /// Sends a raw binary PUT of one item to an existing package: the payload
    /// is the body, the metadata travels in the <c>X-Content-Kind</c> and
    /// <c>X-Content-Meta</c> headers and <c>Content-Length</c> is the declared
    /// size.
    /// </summary>
    /// <param name="declaredSize">
    /// Value of the <c>Content-Length</c> header. Defaults to the actual
    /// payload length; pass a different value to exercise size validation.
    /// </param>
    protected async Task<HttpResponseMessage> SendUploadItemAsync(
        Guid packageId,
        string kind,
        byte[] bytes,
        string meta = "bWV0YQ",
        Guid? contentId = null,
        Guid? userId = null,
        long? declaredSize = null,
        string? uploadToken = null)
    {
        var content = new ByteArrayContent(bytes)
        {
            Headers =
            {
                ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream")
            }
        };
        if (declaredSize.HasValue)
        {
            content.Headers.ContentLength = declaredSize;
        }

        return await SendRawUploadAsync(
            packageId, contentId ?? Guid.NewGuid(), kind, meta, content, userId, uploadToken);
    }

    /// <summary>
    /// Sends an arbitrary body to the upload endpoint with explicit metadata
    /// headers, so tests can exercise missing/wrong content types and sizes.
    /// </summary>
    protected async Task<HttpResponseMessage> SendRawUploadAsync(
        Guid packageId,
        Guid contentId,
        string? kind,
        string? meta,
        HttpContent content,
        Guid? userId = null,
        string? uploadToken = null)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/v1/content/package/{packageId}/content/{contentId}")
        {
            Content = content
        };
        if (kind is not null)
        {
            request.Headers.Add("X-Content-Kind", kind);
        }
        if (meta is not null)
        {
            request.Headers.Add("X-Content-Meta", meta);
        }
        AddIdentity(request, userId);
        request.Headers.Add("X-Upload-Token", ResolveUploadToken(packageId, uploadToken));

        return await Client.SendAsync(request);
    }

    protected async Task<HttpResponseMessage> GetPackageAsync(
        Guid packageId,
        Guid? userId = null,
        string? unlockProof = null,
        string? accessSession = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/content/package/{packageId}");
        AddIdentity(request, userId);
        if (unlockProof is not null)
        {
            request.Headers.Add("X-Unlock-Proof", unlockProof);
        }
        if (accessSession is not null)
        {
            request.Headers.Add("X-Access-Session", accessSession);
        }

        return await Client.SendAsync(request);
    }

    /// <summary>
    /// Creates a code-mode package: the verifier is the body value and the
    /// proof is the same string in <c>X-Unlock-Proof</c> (the client knows the
    /// secret before it creates the package).
    /// </summary>
    protected async Task<ContentPackageOwnerResponse> CreateShortCodePackageAsync(
        Guid? packageId = null,
        Guid? userId = null,
        string? verifier = null)
    {
        var proof = verifier ?? Verifier();
        var response = await SendCreatePackageAsync(
            PackageRequest(packageId, useShortCode: true, unlockVerifier: proof),
            userId,
            proof);
        var body = await response.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, body);

        var owner = await ReadJsonAsync<ContentPackageOwnerResponse>(response);
        RememberUploadToken(owner);
        return owner;
    }

    /// <summary>
    /// Sends POST /package/code/resolve without identity headers. Pass an
    /// origin to exercise the CORS response headers.
    /// </summary>
    protected async Task<HttpResponseMessage> ResolveShortCodeAsync(string code, string? origin = null)
    {
        using var message = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/v1/content/package/code/resolve")
        {
            Content = JsonContent.Create(new ResolveShortCodeRequest { Code = code }, options: JsonOptions)
        };
        if (origin is not null)
        {
            message.Headers.Add("Origin", origin);
        }
        return await Client.SendAsync(message);
    }

    /// <summary>
    /// Fetches a package and asserts the request succeeded.
    /// </summary>
    protected async Task<ContentPackageDetailsResponse> GetPackageDetailsAsync(
        Guid packageId,
        Guid? userId = null,
        string? unlockProof = null,
        string? accessSession = null)
    {
        var response = await GetPackageAsync(packageId, userId, unlockProof, accessSession);
        var body = await response.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, body);

        return await ReadJsonAsync<ContentPackageDetailsResponse>(response);
    }

    /// <summary>
    /// Sends GET /packages with an optional page size and cursor.
    /// </summary>
    protected async Task<HttpResponseMessage> ListPackagesAsync(
        Guid? userId = null,
        int? take = null,
        string? cursor = null)
    {
        var query = new List<string>();
        if (take.HasValue)
        {
            query.Add($"take={take.Value}");
        }

        if (!string.IsNullOrEmpty(cursor))
        {
            query.Add($"cursor={Uri.EscapeDataString(cursor)}");
        }

        var url = "/api/v1/content/packages" + (query.Count > 0 ? "?" + string.Join("&", query) : string.Empty);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        AddIdentity(request, userId);
        return await Client.SendAsync(request);
    }

    protected static string DownloadUrl(Guid packageId, Guid contentId)
        => $"/api/v1/content/package/{packageId}/content/{contentId}/download";

    /// <summary>
    /// Fetches a content item with the package's access session.
    /// </summary>
    protected async Task<HttpResponseMessage> SendDownloadAsync(
        string downloadUrl,
        string? accessSession,
        Guid? userId = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
        if (accessSession is not null)
        {
            request.Headers.Add("X-Access-Session", accessSession);
        }
        AddIdentity(request, userId);
        return await Client.SendAsync(request);
    }

    protected async Task<HttpResponseMessage> DeletePackageAsync(Guid packageId, Guid? userId = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/content/packages/{packageId}");
        AddIdentity(request, userId);
        return await Client.SendAsync(request);
    }

    /// <summary>
    /// Invokes the hosted cleanup service's private run method directly. The
    /// host starts the service with a long interval, so the next timer tick
    /// would never arrive during a test.
    /// </summary>
    protected Task RunCleanupAsync()
    {
        var cleanup = Services.GetServices<IHostedService>().OfType<CleanupService>().Single();
        var method = typeof(CleanupService)
            .GetMethod("RunCleanupAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

        return (Task)method.Invoke(cleanup, [CancellationToken.None])!;
    }

    /// <summary>
    /// Counts all objects in the test's RustFS bucket.
    /// </summary>
    protected async Task<int> CountStoredObjectsAsync()
    {
        try
        {
            var response = await S3Client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = BucketName });
            return response.S3Objects?.Count ?? 0;
        }
        catch (NoSuchBucketException)
        {
            // No upload ever reached S3, so the bucket was never created.
            return 0;
        }
    }

    /// <summary>
    /// Reads package/content row counts directly from the real Postgres database.
    /// </summary>
    protected static async Task<(int PackageCount, int ContentCount)> GetDatabaseCountsAsync()
    {
        await using var connection = new NpgsqlConnection(Database.ConnectionString);
        await connection.OpenAsync();

        var packageCount = await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM content_packages");
        var contentCount = await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM contents");

        return (packageCount, contentCount);
    }

    /// <summary>
    /// Reads the stored unlock verifier for a package directly from Postgres.
    /// </summary>
    protected static async Task<string?> GetStoredUnlockVerifierAsync(Guid packageId)
    {
        await using var connection = new NpgsqlConnection(Database.ConnectionString);
        await connection.OpenAsync();

        return await connection.ExecuteScalarAsync<string?>(
            "SELECT unlock_verifier FROM content_packages WHERE id = @PackageId",
            new { PackageId = packageId });
    }

    protected static void AddIdentity(HttpRequestMessage request, Guid? userId)
    {
        if (userId.HasValue)
        {
            request.Headers.Add(TestAuthHandler.UserIdHeader, userId.Value.ToString());
        }
    }

    private void RememberUploadToken(ContentPackageOwnerResponse owner)
    {
        if (!string.IsNullOrEmpty(owner.UploadToken))
        {
            _uploadTokens[owner.Id] = owner.UploadToken;
        }
    }

    protected string? UploadTokenFor(Guid packageId)
        => _uploadTokens.GetValueOrDefault(packageId);

    /// <summary>
    /// Adds the upload token for a package to a hand-built request.
    /// </summary>
    protected void AddUploadToken(HttpRequestMessage request, Guid packageId)
        => request.Headers.Add("X-Upload-Token", ResolveUploadToken(packageId, explicitToken: null));

    /// <summary>
    /// Placeholder presented when a test uploads without a token it created.
    /// It must be well-formed so the request reaches the owner check instead
    /// of failing the shape check first; it never matches any stored hash.
    /// </summary>
    private static readonly string UnregisteredUploadToken = OpaqueToken.Create();

    private string ResolveUploadToken(Guid packageId, string? explicitToken)
        => explicitToken ?? UploadTokenFor(packageId) ?? UnregisteredUploadToken;

    protected static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response)
    {
        var stream = await response.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions)
               ?? throw new AssertFailedException($"Expected a {typeof(T).Name} in the response body but got none.");
    }

    protected static async Task<ProblemBody> ReadProblemAsync(HttpResponseMessage response)
    {
        var stream = await response.Content.ReadAsStreamAsync();
        using var document = await JsonDocument.ParseAsync(stream);
        var root = document.RootElement;

        var status = root.TryGetProperty("status", out var statusElement) && statusElement.TryGetInt32(out var parsedStatus)
            ? parsedStatus
            : (int)response.StatusCode;
        var title = root.TryGetProperty("title", out var titleElement)
            ? titleElement.GetString() ?? string.Empty
            : string.Empty;
        var detail = root.TryGetProperty("detail", out var detailElement) ? detailElement.GetString() : null;
        var type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;

        return new ProblemBody(status, title, detail, type);
    }

    /// <summary>
    /// Base64url-encoded opaque metadata blob used by upload requests.
    /// </summary>
    protected static string MetaFor(string? name, string mime)
        => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { name, mime })));

    /// <summary>
    /// Base64url verifier of 32 bytes, e.g. for protected packages.
    /// </summary>
    protected static string Verifier(byte fill = 1)
        => Base64Url.EncodeToString(Enumerable.Repeat(fill, 32).ToArray());

    protected sealed record ProblemBody(int Status, string Title, string? Detail, string? Type);
}
