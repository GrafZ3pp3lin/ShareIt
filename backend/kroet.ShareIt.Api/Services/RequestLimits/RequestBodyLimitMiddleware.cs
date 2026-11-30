using System.Net.Http.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;

namespace kroet.ShareIt.Api.Services.RequestLimits;

/// <summary>
/// Caps the JSON request body for the named minimal-API endpoints before model
/// binding reads it. Endpoint filters are too late: minimal API body binding
/// may already have consumed the JSON payload. A declared oversized
/// <c>Content-Length</c> is rejected immediately; a chunked body is bounded by
/// the replacement request stream and by Kestrel's body-size feature.
/// </summary>
public sealed class RequestBodyLimitMiddleware(RequestDelegate next)
{
    private const int CreatePackageLimitBytes = 16 * 1024;
    private const int ResolveShortCodeLimitBytes = 1024;

    private static readonly Dictionary<string, long> LimitsByEndpointName = new(StringComparer.Ordinal)
    {
        ["CreatePackage"] = CreatePackageLimitBytes,
        ["ResolveShortCode"] = ResolveShortCodeLimitBytes
    };

    public async Task InvokeAsync(HttpContext context)
    {
        var endpointName = context.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName;
        if (endpointName is null || !LimitsByEndpointName.TryGetValue(endpointName, out var limit))
        {
            await next(context);
            return;
        }

        if (context.Request.ContentLength > limit)
        {
            await WriteTooLargeAsync(context, limit);
            return;
        }

        var bodySizeFeature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodySizeFeature is { IsReadOnly: false })
        {
            bodySizeFeature.MaxRequestBodySize = limit;
        }

        var originalBody = context.Request.Body;
        context.Request.Body = new RequestSizeLimitStream(originalBody, limit);

        try
        {
            await next(context);

            // Minimal-API JSON binding catches BadHttpRequestException itself,
            // logs it and only sets StatusCode = 413. Finish that response with
            // the same ProblemDetails as the declared-length path. Endpoint 413s
            // set a content type, so this only touches the binding failure.
            if (context.Response is
                { StatusCode: StatusCodes.Status413PayloadTooLarge, HasStarted: false, ContentType: null })
            {
                await WriteTooLargeAsync(context, limit);
            }
        }
        catch (RequestBodyTooLargeException) when (!context.Response.HasStarted)
        {
            await WriteTooLargeAsync(context, limit);
        }
        catch (BadHttpRequestException ex)
            when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge && !context.Response.HasStarted)
        {
            // Belt-and-braces for a body read that escapes minimal-API
            // binding; .NET 11's JSON binding catches this first, which the
            // status check above handles.
            await WriteTooLargeAsync(context, limit);
        }
        finally
        {
            context.Request.Body = originalBody;
        }
    }

    private static Task WriteTooLargeAsync(HttpContext context, long limit)
    {
        context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
        return context.Response.WriteAsJsonAsync(
            new ProblemDetails
            {
                Title = "Request body too large",
                Detail = $"The request body must not exceed {limit} bytes.",
                Status = StatusCodes.Status413PayloadTooLarge
            },
            options: null,
            contentType: "application/problem+json");
    }
}

/// <summary>
/// Read-only wrapper that rejects a stream once it produces more than the
/// configured number of bytes. This also bounds chunked bodies, where no
/// <c>Content-Length</c> is available up front.
/// </summary>
internal sealed class RequestSizeLimitStream(Stream inner, long limit) : Stream
{
    private long _read;

    public override bool CanRead => inner.CanRead;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
        => Count(inner.Read(buffer, offset, count));

    public override int Read(Span<byte> buffer)
        => Count(inner.Read(buffer));

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsyncCore(() => inner.ReadAsync(buffer, offset, count, cancellationToken));

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        => new(ReadAsyncCore(() => inner.ReadAsync(buffer, cancellationToken).AsTask()));

    private int Count(int read)
    {
        _read += read;
        if (_read > limit)
        {
            throw new RequestBodyTooLargeException();
        }

        return read;
    }

    private async Task<int> ReadAsyncCore(Func<Task<int>> read)
    {
        var result = await read();
        return Count(result);
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        // The request pipeline owns the underlying body; only stop using it.
        base.Dispose(disposing);
    }
}

internal sealed class RequestBodyTooLargeException : Exception
{
}
