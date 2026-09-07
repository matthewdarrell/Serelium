using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Interfaces;
using BudgetApp.Web.Hosting;
using Microsoft.JSInterop;

namespace BudgetApp.Web.Services;

/// <summary>
/// Switches the active plan, persists it in a cookie, and restores it on circuit start.
/// </summary>
public class PlanSelectionService
{
    private readonly IPlanContextService _planContext;
    private readonly IWorkspaceContext _workspace;
    private readonly IBudgetPlanService _plans;
    private readonly IHttpContextAccessor _http;
    private readonly IJSRuntime _js;

    public PlanSelectionService(
        IPlanContextService planContext,
        IWorkspaceContext workspace,
        IBudgetPlanService plans,
        IHttpContextAccessor http,
        IJSRuntime js)
    {
        _planContext = planContext;
        _workspace = workspace;
        _plans = plans;
        _http = http;
        _js = js;
    }

    public async Task RestoreAsync()
    {
        var raw = _http.HttpContext?.Request.Cookies[ActivePlanCookie.Name];
        if (!ActivePlanCookie.TryParse(raw, out var workspaceId, out var planId))
            return;
        if (_workspace.WorkspaceId != workspaceId)
            return;

        var plan = await _plans.GetPlanAsync(planId);
        if (plan == null || !plan.IsActive)
            return;

        _planContext.SetActivePlan(plan.Id, plan.Name);
    }

    public async Task SelectAsync(int? planId, string? planName)
    {
        _planContext.SetActivePlan(planId, planName);
        await WriteCookieAsync(planId);
    }

    private async Task WriteCookieAsync(int? planId)
    {
        string? value = null;
        if (planId is int id && _workspace.WorkspaceId is int workspaceId)
            value = ActivePlanCookie.Format(workspaceId, id);

        try
        {
            await _js.InvokeVoidAsync("setActivePlanCookie", value);
        }
        catch (InvalidOperationException)
        {
            // JS not available during prerender / first HTTP render.
        }
        catch (JSDisconnectedException)
        {
        }
    }
}
