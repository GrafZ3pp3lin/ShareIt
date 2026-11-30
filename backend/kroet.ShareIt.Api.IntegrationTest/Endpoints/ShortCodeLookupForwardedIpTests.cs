using System.Net;
using System.Net.Http.Json;
using kroet.ShareIt.Api.Content.Dtos;
using kroet.ShareIt.Api.IntegrationTest.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace kroet.ShareIt.Api.IntegrationTest.Endpoints;

/// <summary>
/// The per-IP lookup limit uses the forwarded client address. This pins the
/// proxy trust model: the API must not be exposed directly, because a caller
/// can otherwise choose its own partition by spoofing X-Forwarded-For.
/// </summary>
[TestClass]
public sealed class ShortCodeLookupForwardedIpTests : ShareItApiTestBase
{
    protected override IReadOnlyDictionary<string, string?> Settings { get; } = new Dictionary<string, string?>
    {
        ["RateLimitSettings:ShortCodeLookupPermitLimit"] = "1",
        ["RateLimitSettings:ShortCodeLookupWindowMinutes"] = "15",
        // This test exercises the trusted-proxy path; it must opt in
        // explicitly because production starts with no trusted networks.
        ["ForwardedHeaders:TrustAll"] = "true"
    };

    [TestMethod]
    public async Task ResolveShortCode_UsesForwardedClientIpForThePerIpLimit()
    {
        var first = await ResolveFromAsync("198.51.100.10");
        Assert.AreEqual(HttpStatusCode.NotFound, first.StatusCode);

        var sameClient = await ResolveFromAsync("198.51.100.10");
        Assert.AreEqual(HttpStatusCode.TooManyRequests, sameClient.StatusCode);

        var otherClient = await ResolveFromAsync("198.51.100.11");
        Assert.AreEqual(HttpStatusCode.NotFound, otherClient.StatusCode);
    }

    private async Task<HttpResponseMessage> ResolveFromAsync(string forwardedFor)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/v1/content/package/code/resolve")
        {
            Content = JsonContent.Create(new ResolveShortCodeRequest { Code = "AB!" }, options: JsonOptions)
        };
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return await Client.SendAsync(request);
    }
}

/// <summary>
/// Without an explicit trust configuration the API ignores forwarded headers,
/// so a direct caller cannot choose its rate-limit partition by rotating
/// X-Forwarded-For values.
/// </summary>
[TestClass]
public sealed class UntrustedForwardedIpTests : ShareItApiTestBase
{
    protected override IReadOnlyDictionary<string, string?> Settings { get; } = new Dictionary<string, string?>
    {
        ["RateLimitSettings:ShortCodeLookupPermitLimit"] = "1",
        ["RateLimitSettings:ShortCodeLookupWindowMinutes"] = "15",
        ["ForwardedHeaders:KnownNetworks:0"] = "10.0.0.0/8"
    };

    protected override Action<IServiceCollection> ConfigureTestServices => services =>
        services.AddSingleton<IStartupFilter>(
            new RemoteIpStartupFilter(IPAddress.Parse("198.51.100.5")));

    [TestMethod]
    public async Task ResolveShortCode_IgnoresForwardedForFromAnUntrustedCaller()
    {
        var first = await ResolveFromAsync("198.51.100.10");
        Assert.AreEqual(HttpStatusCode.NotFound, first.StatusCode);

        var spoofed = await ResolveFromAsync("198.51.100.11");
        Assert.AreEqual(HttpStatusCode.TooManyRequests, spoofed.StatusCode);
    }

    private async Task<HttpResponseMessage> ResolveFromAsync(string forwardedFor)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/v1/content/package/code/resolve")
        {
            Content = JsonContent.Create(new ResolveShortCodeRequest { Code = "AB!" }, options: JsonOptions)
        };
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return await Client.SendAsync(request);
    }
}

/// <summary>
/// TestServer has no peer address, so forwarded-header trust checks cannot be
/// exercised without setting one explicitly. This filter runs before the
/// API's forwarded-header middleware.
/// </summary>
internal sealed class RemoteIpStartupFilter(IPAddress address) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = address;
                return nextMiddleware(context);
            });
            next(app);
        };
}
