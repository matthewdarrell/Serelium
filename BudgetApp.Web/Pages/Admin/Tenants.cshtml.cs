using System.Security.Claims;
using BudgetApp.Core.Billing;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Identity;
using BudgetApp.Web.Api;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace BudgetApp.Web.Pages.Admin;

public class TenantsModel : PageModel
{
    private readonly ITenantAdminService _tenants;
    private readonly IOptions<SaasOptions> _options;

    public TenantsModel(ITenantAdminService tenants, IOptions<SaasOptions> options)
    {
        _tenants = tenants;
        _options = options;
    }

    public IReadOnlyList<TenantAdminRow> Rows { get; private set; } = [];
    public IReadOnlyList<AuditEvent> RecentAudit { get; private set; } = [];
    public string? Error { get; private set; }

    [BindProperty]
    public int WorkspaceId { get; set; }

    [BindProperty]
    public int Days { get; set; } = 14;

    [BindProperty]
    public string? Note { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var denied = Guard();
        if (denied != null)
            return denied;

        await LoadAsync(cancellationToken);
        return Page();
    }

    public Task<IActionResult> OnPostExtendAsync(CancellationToken cancellationToken) =>
        ChangeAsync(cancellationToken, () => _tenants.ExtendTrialAsync(WorkspaceId, Days, Note, UserId(), cancellationToken));

    public Task<IActionResult> OnPostCompedAsync(CancellationToken cancellationToken) =>
        ChangeAsync(cancellationToken, () => _tenants.MarkCompedAsync(WorkspaceId, Note, UserId(), cancellationToken));

    private async Task<IActionResult> ChangeAsync(CancellationToken cancellationToken, Func<Task> change)
    {
        var denied = Guard();
        if (denied != null)
            return denied;

        try
        {
            await change();
            return RedirectToPage();
        }
        catch (UnauthorizedAccessException)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException)
        {
            Error = ex.Message;
            Response.StatusCode = StatusCodes.Status400BadRequest;
            await LoadAsync(cancellationToken);
            return Page();
        }
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        Rows = await _tenants.ListAsync(cancellationToken);
        RecentAudit = await _tenants.RecentAuditAsync(20, cancellationToken);
    }

    private IActionResult? Guard()
    {
        if (!_options.Value.Enabled)
            return NotFound();
        if (PresentedApiKey.From(Request) != null)
            return StatusCode(StatusCodes.Status403Forbidden);
        if (User.Identity?.IsAuthenticated != true)
            return Challenge();
        if (!User.HasClaim(WorkspaceClaimTypes.IsSystemAdmin, "true"))
            return StatusCode(StatusCodes.Status403Forbidden);
        return null;
    }

    private string UserId() => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
}
