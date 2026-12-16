using System.Security.Claims;
using System.Text.Json;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;

namespace BudgetApp.Web.Hosting;

/// <summary>
/// Cookie-only stand-in for the Blazor "create API key" button. Mapped only when
/// <c>Saas:LocalSmoke</c> is true, which startup allows solely for an HTTP loopback URL.
/// An API key cannot call it. The plaintext key is returned once and is not logged.
/// </summary>
public static class LocalSmokeEndpoints
{
    public static async Task<IResult> CreateApiKey(
        HttpContext http,
        IApiKeyService keys,
        CancellationToken cancellationToken)
    {
        if (!SaasLocalHttp.IsLoopbackHost(http.Request.Host.Host))
            return Results.Json(new { title = "Forbidden" }, statusCode: StatusCodes.Status403Forbidden);

        var cookie = http.User.Identities.FirstOrDefault(identity =>
            identity.IsAuthenticated
            && identity.AuthenticationType == IdentityConstants.ApplicationScheme);
        if (cookie == null)
        {
            var status = http.User.Identity?.IsAuthenticated == true
                ? StatusCodes.Status403Forbidden
                : StatusCodes.Status401Unauthorized;
            return Results.Json(new { title = status == StatusCodes.Status401Unauthorized ? "Unauthorized" : "Forbidden" }, statusCode: status);
        }

        var userId = cookie.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var workspaceRaw = cookie.FindFirst(WorkspaceClaimTypes.WorkspaceId)?.Value;
        if (string.IsNullOrEmpty(userId) || !int.TryParse(workspaceRaw, out var workspaceId) || workspaceId <= 0)
            return Results.Json(new { title = "Unauthorized" }, statusCode: StatusCodes.Status401Unauthorized);

        var name = "local-smoke";
        if (http.Request.ContentLength is > 0)
        {
            try
            {
                var body = await http.Request.ReadFromJsonAsync<LocalSmokeKeyBody>(cancellationToken);
                if (!string.IsNullOrWhiteSpace(body?.Name))
                    name = body.Name.Trim();
            }
            catch (JsonException)
            {
                return Results.BadRequest();
            }
        }

        try
        {
            var created = await keys.CreateAsync(userId, workspaceId, name);
            return Results.Json(new
            {
                apiKey = created.PlaintextKey,
                workspaceId,
                prefix = created.KeyPrefix
            });
        }
        catch (ArgumentException)
        {
            return Results.BadRequest();
        }
        catch (UnauthorizedAccessException)
        {
            return Results.Json(new { title = "Forbidden" }, statusCode: StatusCodes.Status403Forbidden);
        }
        catch (SubscriptionRequiredException)
        {
            return Results.Problem(title: "Payment required", statusCode: StatusCodes.Status402PaymentRequired);
        }
    }

    private sealed class LocalSmokeKeyBody
    {
        public string? Name { get; set; }
    }
}
