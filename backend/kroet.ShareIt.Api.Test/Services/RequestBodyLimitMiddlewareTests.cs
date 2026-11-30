using System.Text.Json;
using kroet.ShareIt.Api.Services.RequestLimits;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Mvc;

namespace kroet.ShareIt.Api.Test.Services;

/// <summary>
/// Minimal-API JSON binding catches Kestrel's <c>BadHttpRequestException</c>
/// itself and only sets the status code. The middleware must finish that
/// response with the same ProblemDetails the declared-length path returns.
/// </summary>
[TestClass]
public sealed class RequestBodyLimitMiddlewareTests
{
    private sealed record FakeEndpointName(string EndpointName) : IEndpointNameMetadata;

    [TestMethod]
    public async Task BindingFailure_GetsTheProblemDetailsBody()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        context.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new FakeEndpointName("CreatePackage")),
            "CreatePackage"));

        var middleware = new RequestBodyLimitMiddleware(_ =>
        {
            // What RequestDelegateFactory does after swallowing the 413.
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.AreEqual(StatusCodes.Status413PayloadTooLarge, context.Response.StatusCode);
        Assert.AreEqual("application/problem+json", context.Response.ContentType);

        context.Response.Body.Position = 0;
        var problem = await JsonSerializer.DeserializeAsync<ProblemDetails>(context.Response.Body);
        Assert.AreEqual("Request body too large", problem?.Title);
        Assert.AreEqual(StatusCodes.Status413PayloadTooLarge, problem?.Status);
    }

    [TestMethod]
    public async Task Endpoint413WithItsOwnBody_IsLeftAlone()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        context.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new FakeEndpointName("CreatePackage")),
            "CreatePackage"));

        var middleware = new RequestBodyLimitMiddleware(async httpContext =>
        {
            httpContext.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            httpContext.Response.ContentType = "application/problem+json";
            await httpContext.Response.WriteAsync("""{"title":"Storage quota exceeded"}""");
        });

        await middleware.InvokeAsync(context);

        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body);
        Assert.AreEqual("""{"title":"Storage quota exceeded"}""", await reader.ReadToEndAsync());
    }
}
