using BudgetApp.Web.Api.V1;

namespace BudgetApp.Web.Api;

/// <summary>
/// Stamps every <c>/api/v1</c> response with the global docs version so an agent
/// that already calls any route can discover a new document. Docs and onboarding are included.
/// </summary>
public sealed class ApiDocsVersionMiddleware
{
    private readonly RequestDelegate _next;

    public ApiDocsVersionMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public Task InvokeAsync(HttpContext http)
    {
        if (http.Request.Path.StartsWithSegments("/api/v1"))
        {
            Apply(http);
            http.Response.OnStarting(static state =>
            {
                Apply((HttpContext)state!);
                return Task.CompletedTask;
            }, http);
        }

        return _next(http);
    }

    internal static void Apply(HttpContext http)
    {
        if (http.Response.HasStarted)
            return;

        var headers = http.Response.Headers;
        var docsPath = ApiVersionInfo.DocsPath(http.Request.PathBase);
        headers[ApiVersionInfo.DocsVersionHeader] = ApiVersionInfo.DocsVersion;
        headers[ApiVersionInfo.AppVersionHeader] = ApiVersionInfo.AppVersion;
        headers[ApiVersionInfo.DocsUrlHeader] = docsPath;

        if (!http.Request.Headers.TryGetValue(ApiVersionInfo.KnownDocsVersionHeader, out var known)
            || !ApiVersionInfo.IsStaleKnownVersion(known.ToString()))
        {
            headers.Remove(ApiVersionInfo.UpdateAvailableHeader);
            headers.Remove(ApiVersionInfo.NoticeHeader);
            return;
        }

        headers[ApiVersionInfo.UpdateAvailableHeader] = "true";
        headers[ApiVersionInfo.NoticeHeader] = ApiVersionInfo.UpdateNotice(docsPath);
    }
}
