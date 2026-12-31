using System.Security.Claims;
using BudgetApp.Core.Billing;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Interfaces;
using BudgetApp.Web.Api;
using BudgetApp.Web.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace BudgetApp.Web.Pages;

public class BillingModel : PageModel
{
    private readonly IBillingService _billing;
    private readonly IOptions<SaasOptions> _options;

    public BillingModel(IBillingService billing, IOptions<SaasOptions> options)
    {
        _billing = billing;
        _options = options;
    }

    public BillingPage? Billing { get; private set; }
    public string? Error { get; private set; }
    public string? Message { get; private set; }
    public bool FreeBilling => _options.Value.FreeBilling;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var denied = Guard();
        if (denied != null)
            return denied;

        try
        {
            await LoadAsync(cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (Request.Query["checkout"] == "success")
            Message = "Checkout returned. Subscription status updates when the webhook arrives.";
        else if (Request.Query["checkout"] == "cancel")
            Message = "Checkout was canceled.";
        return Page();
    }

    public Task<IActionResult> OnPostCheckoutAsync(CancellationToken cancellationToken) =>
        StartAsync(cancellationToken, (userId, baseUrl) => _billing.StartCheckoutAsync(
            userId,
            baseUrl + "/billing?checkout=success",
            baseUrl + "/billing?checkout=cancel",
            cancellationToken));

    public Task<IActionResult> OnPostPortalAsync(CancellationToken cancellationToken) =>
        StartAsync(cancellationToken, (userId, baseUrl) => _billing.StartPortalAsync(
            userId,
            baseUrl + "/billing",
            cancellationToken));

    private async Task<IActionResult> StartAsync(
        CancellationToken cancellationToken,
        Func<string, string, Task<BillingSession>> start)
    {
        var denied = Guard();
        if (denied != null)
            return denied;

        var userId = UserId();
        try
        {
            var session = await start(userId, SaasLinks.BaseUrl(Request, _options.Value));
            if (string.IsNullOrWhiteSpace(session.Url))
                throw new InvalidOperationException("Stripe did not return a billing URL.");
            return Redirect(session.Url);
        }
        catch (UnauthorizedAccessException)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }
        catch (InvalidOperationException ex)
        {
            Error = ex.Message;
            Response.StatusCode = StatusCodes.Status400BadRequest;
            await LoadAsync(cancellationToken);
            return Page();
        }
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            Billing = await _billing.GetForActorAsync(UserId(), cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            throw;
        }
        catch (InvalidOperationException ex)
        {
            Error ??= ex.Message;
        }
    }

    private IActionResult? Guard()
    {
        if (!_options.Value.Enabled)
            return NotFound();
        if (PresentedApiKey.From(Request) != null)
            return StatusCode(StatusCodes.Status403Forbidden);
        if (User.Identity?.IsAuthenticated != true)
            return Challenge();
        return null;
    }

    private string UserId() => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
}
