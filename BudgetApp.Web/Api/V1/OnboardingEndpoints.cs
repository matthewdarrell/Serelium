using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Configuration;
using BudgetApp.Web.Api;
using BudgetApp.Web.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace BudgetApp.Web.Api.V1;

public static class OnboardingEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static void Map(RouteGroupBuilder api)
    {
        MapDocument(api, "/docs", "GetAgentDocs");
        MapDocument(api, "/onboarding", "GetAgentOnboarding");
    }

    private static void MapDocument(RouteGroupBuilder api, string pattern, string name)
    {
        api.MapGet(pattern, GetAsync)
            .AllowAnonymous()
            .DisableRateLimiting()
            .WithName(name)
            .WithTags("Onboarding")
            .WithSummary("How a new agent learns the app, asks the user for an API key, and keeps bank data current. No key required. An invalid key is ignored. GET /api/v1/docs and GET /api/v1/onboarding return the same document.");
    }

    internal static string BaseUrl(HttpRequest request)
    {
        var pathBase = request.PathBase.HasValue ? request.PathBase.Value! : "";
        if (pathBase == "/")
            pathBase = "";
        return $"{request.Scheme}://{request.Host}{pathBase}";
    }

    private static async Task<IResult> GetAsync(HttpContext http, IApiKeyService keys, IOptions<SaasOptions> saasOptions)
    {
        if (!TryFormat(http.Request, out var markdown, out var error))
            return error!;

        // This route is excluded from ApiWorkspaceMiddleware. Do not set IWorkspaceContext.
        // A missing key skips the lookup. An unusable key is anonymous, not a 401.
        OnboardingConnection? connection = null;
        var presented = PresentedApiKey.From(http.Request);
        if (presented != null)
        {
            var authenticated = await keys.AuthenticateAsync(presented);
            if (authenticated != null)
            {
                connection = new OnboardingConnection
                {
                    KeyValid = true,
                    WorkspaceId = authenticated.WorkspaceId,
                    WorkspaceName = authenticated.WorkspaceName
                };
            }
        }

        var options = saasOptions.Value;
        var baseUrl = !string.IsNullOrWhiteSpace(options.PublicBaseUrl)
            ? options.PublicBaseUrl.TrimEnd('/')
            : (options.Enabled ? SaasLinks.BaseUrl(http.Request, options) : BaseUrl(http.Request));
        var document = OnboardingDocumentBuilder.Build(baseUrl, connection, options.Enabled ? options : null);
        if (!markdown)
            return Results.Json(document, Json);

        return Results.Text(
            OnboardingMarkdown.Render(document),
            "text/markdown; charset=utf-8",
            Encoding.UTF8);
    }

    private static bool TryFormat(HttpRequest request, out bool markdown, out IResult? error)
    {
        markdown = false;
        error = null;
        if (request.Query.TryGetValue("format", out var formatValues))
        {
            var format = formatValues.ToString().Trim();
            if (format.Equals("markdown", StringComparison.OrdinalIgnoreCase))
            {
                markdown = true;
                return true;
            }

            if (format.Equals("json", StringComparison.OrdinalIgnoreCase) || format.Length == 0)
                return true;

            error = ApiProblems.Validation("format", "format must be json or markdown.");
            return false;
        }

        foreach (var item in request.Headers.Accept)
        {
            if (item != null && item.Contains("text/markdown", StringComparison.OrdinalIgnoreCase))
            {
                markdown = true;
                return true;
            }
        }

        return true;
    }
}
