namespace kroet.ShareIt.Api.Services;

/// <summary>
/// Defaults every <c>/api</c> response to <c>Cache-Control: no-store</c>,
/// including problem responses and owner list responses. Endpoints that can
/// set a more specific policy still win; the rate-limit rejection path already
/// writes its own <c>no-store</c>.
/// </summary>
public static class ApiCachePolicyExtensions
{
    public static IApplicationBuilder UseApiCachePolicy(this IApplicationBuilder app)
        => app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.OnStarting(static state =>
                {
                    var response = ((HttpContext)state).Response;
                    if (response.Headers.CacheControl.Count == 0)
                    {
                        response.Headers.CacheControl = "no-store";
                    }

                    return Task.CompletedTask;
                }, context);
            }

            await next(context);
        });
}
