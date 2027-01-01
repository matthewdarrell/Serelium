using System.Security.Claims;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication;

namespace BudgetApp.Web.Api;

/// <summary>
/// Copies the API key principal onto <see cref="IWorkspaceContext"/> (and the optional
/// plan header onto <see cref="IPlanContextService"/>) before endpoint services are constructed.
/// UnitOfWork reads those scoped values in its constructor, so a later endpoint filter is too late.
/// </summary>
public class ApiWorkspaceMiddleware
{
    private readonly RequestDelegate _next;

    public ApiWorkspaceMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext http)
    {
        // OpenAPI, docs, and onboarding are anonymous. Those routes must not resolve a workspace,
        // apply X-Budget-Plan, or touch tenant rows. The endpoint itself looks up only
        // the workspace name when the presented key authenticates.
        var api = http.Request.Path.StartsWithSegments("/api");
        var mcp = http.Request.Path.StartsWithSegments("/mcp");
        if ((!api && !mcp)
            || http.Request.Path.StartsWithSegments("/api/v1/openapi.json")
            || http.Request.Path.StartsWithSegments("/api/v1/onboarding")
            || http.Request.Path.StartsWithSegments("/api/v1/docs")
            || http.Request.Path.StartsWithSegments("/api/v1/oauth"))
        {
            await _next(http);
            return;
        }

        if (http.User.Identity?.IsAuthenticated != true)
        {
            var auth = await http.AuthenticateAsync(ApiKeyDefaults.Scheme);
            if (auth.Succeeded && auth.Principal != null)
                http.User = auth.Principal;
        }

        var user = http.User;
        if (user.Identity?.IsAuthenticated != true)
        {
            await _next(http);
            return;
        }

        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        var workspaceRaw = user.FindFirst(WorkspaceClaimTypes.WorkspaceId)?.Value;
        if (string.IsNullOrEmpty(userId) || !int.TryParse(workspaceRaw, out var workspaceId) || workspaceId <= 0)
        {
            await Results.Problem(
                title: "Unauthorized",
                detail: "API key is not linked to a workspace.",
                statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(http);
            return;
        }

        http.RequestServices.GetRequiredService<IWorkspaceContext>().Set(
            workspaceId,
            userId,
            user.HasClaim(WorkspaceClaimTypes.IsSystemAdmin, "true"),
            user.HasClaim(WorkspaceClaimTypes.IsWorkspaceOwner, "true"));

        if (http.Request.Headers.TryGetValue(ApiKeyDefaults.PlanHeaderName, out var planHeader))
        {
            var raw = planHeader.ToString().Trim();
            if (raw.Length > 0 && !raw.Equals("real", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(raw, out var planId) || planId <= 0)
                {
                    await ApiProblems.Validation(
                        ApiKeyDefaults.PlanHeaderName,
                        "Plan id must be a positive integer. Omit the header for the real budget.").ExecuteAsync(http);
                    return;
                }

                var plan = await http.RequestServices.GetRequiredService<IBudgetPlanService>().GetPlanAsync(planId);
                if (plan == null)
                {
                    await ApiProblems.BadRequest("X-Budget-Plan does not match a plan in this workspace.").ExecuteAsync(http);
                    return;
                }

                http.RequestServices.GetRequiredService<IPlanContextService>().SetActivePlan(plan.Id, plan.Name);
            }
        }

        await _next(http);
    }
}
