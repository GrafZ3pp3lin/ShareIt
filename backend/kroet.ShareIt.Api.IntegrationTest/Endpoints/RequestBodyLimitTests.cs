using System.Net;
using System.Net.Http.Headers;
using System.Text;
using kroet.ShareIt.Api.IntegrationTest.Infrastructure;

namespace kroet.ShareIt.Api.IntegrationTest.Endpoints;

/// <summary>
/// The JSON endpoints have endpoint-specific body caps that run before model
/// binding: a declared oversized Content-Length is rejected immediately and a
/// chunked body is bounded while it is read.
/// </summary>
[TestClass]
public sealed class RequestBodyLimitTests : ShareItApiTestBase
{
    [TestMethod]
    public async Task CreatePackage_WithDeclaredOversizedBody_Returns413()
    {
        using var content = new ByteArrayContent(new byte[16 * 1024 + 1]);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/content/package")
        {
            Content = content
        };

        var response = await Client.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var problem = await ReadProblemAsync(response);
        Assert.AreEqual("Request body too large", problem.Title);
        Assert.AreEqual("no-store", response.Headers.CacheControl?.ToString());
    }

    [TestMethod]
    public async Task CreatePackage_WithOversizedChunkedBody_Returns413()
    {
        var json = $$"""
            {"Id":"{{Guid.NewGuid()}}","TimeToLiveHours":1,"Padding":"{{new string('a', 17 * 1024)}}"}
            """;

        var response = await SendChunkedJsonAsync("/api/v1/content/package", json);

        Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var problem = await ReadProblemAsync(response);
        Assert.AreEqual("Request body too large", problem.Title);
        Assert.AreEqual(0, (await GetDatabaseCountsAsync()).PackageCount);
    }

    [TestMethod]
    public async Task ResolveShortCode_WithOversizedChunkedBody_Returns413()
    {
        var json = $$"""
            {"Code":"ABC","Padding":"{{new string('a', 2 * 1024)}}"}
            """;

        var response = await SendChunkedJsonAsync("/api/v1/content/package/code/resolve", json);

        Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    private async Task<HttpResponseMessage> SendChunkedJsonAsync(string path, string json)
    {
        using var content = new StreamContent(new NonSeekableStream(Encoding.UTF8.GetBytes(json)));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = content
        };
        request.Headers.TransferEncodingChunked = true;

        return await Client.SendAsync(request);
    }

    private sealed class NonSeekableStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}
