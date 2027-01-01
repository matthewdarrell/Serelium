using BudgetApp.Core.Configuration;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Identity;
using BudgetApp.Web.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace BudgetApp.Web.Pages;

[AllowAnonymous]
public class DeviceModel : PageModel
{
    private readonly IDeviceAuthorizationService _devices;
    private readonly UserManager<ApplicationUser> _users;
    private readonly SignInManager<ApplicationUser> _signIn;
    private readonly DeviceAuthRateLimiters _limits;
    private readonly IOptions<SaasOptions> _saas;

    public DeviceModel(
        IDeviceAuthorizationService devices,
        UserManager<ApplicationUser> users,
        SignInManager<ApplicationUser> signIn,
        DeviceAuthRateLimiters limits,
        IOptions<SaasOptions> saas)
    {
        _devices = devices;
        _users = users;
        _signIn = signIn;
        _limits = limits;
        _saas = saas;
    }

    [BindProperty]
    public string UserCode { get; set; } = "";

    [BindProperty]
    public string Password { get; set; } = "";

    [BindProperty]
    public string InviteCode { get; set; } = "";

    public DeviceAuthorizationView? RequestView { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
    public bool SignedIn { get; set; }
    public bool InviteRequired => _saas.Value.Enabled && _saas.Value.InviteRequired;
    public bool SaasEnabled => _saas.Value.Enabled;

    public async Task OnGetAsync(string? user_code)
    {
        if (!string.IsNullOrWhiteSpace(user_code))
            UserCode = user_code;
        if (!string.IsNullOrWhiteSpace(UserCode) && !await AllowLookupAsync())
            return;
        await LoadAsync();
    }

    public async Task<IActionResult> OnPostLookupAsync()
    {
        if (!await AllowLookupAsync())
            return Page();
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostApproveAsync()
    {
        if (!await AllowAsync())
            return Page();

        var user = await _users.GetUserAsync(User);
        if (user == null)
        {
            Error = "Sign in to approve this request.";
            await LoadAsync();
            return Page();
        }

        var result = await _devices.ApproveAsync(UserCode, user.Id, SaasLinks.ClientIp(HttpContext));
        if (!result.Succeeded)
        {
            Error = result.Error;
            await LoadAsync();
            return Page();
        }

        Message = "Approved. Return to your assistant. The key is delivered to the assistant, not shown here.";
        RequestView = null;
        return Page();
    }

    public async Task<IActionResult> OnPostDenyAsync()
    {
        if (!await AllowAsync())
            return Page();

        var user = await _users.GetUserAsync(User);
        if (user == null)
        {
            Error = "Sign in to deny this request.";
            await LoadAsync();
            return Page();
        }

        var result = await _devices.DenyAsync(UserCode, user.Id, SaasLinks.ClientIp(HttpContext));
        if (!result.Succeeded)
        {
            Error = result.Error;
            await LoadAsync();
            return Page();
        }

        Message = "Denied. The assistant will not receive a key.";
        RequestView = null;
        return Page();
    }

    public async Task<IActionResult> OnPostSignupAsync()
    {
        if (!await AllowAsync())
            return Page();

        var result = await _devices.SignupAndApproveAsync(
            UserCode,
            Password,
            InviteCode,
            SaasLinks.BaseUrl(Request, _saas.Value),
            SaasLinks.ClientIp(HttpContext));
        if (!result.Succeeded)
        {
            Error = result.Error;
            await LoadAsync();
            return Page();
        }

        var created = await _users.FindByEmailAsync(RequestView?.Email ?? "")
            ?? await FindByCodeEmailAsync();
        if (created != null)
            await _signIn.SignInAsync(created, isPersistent: true);

        Message = "Account created and access approved. Return to your assistant. The key is delivered to the assistant, not shown here.";
        RequestView = null;
        return Page();
    }

    public async Task<IActionResult> OnPostSignInAsync()
    {
        if (!await AllowAsync())
            return Page();

        await LoadAsync();
        if (RequestView == null)
            return Page();

        var user = await _users.FindByEmailAsync(RequestView.Email) ?? await _users.FindByNameAsync(RequestView.Email);
        if (user == null)
        {
            Error = "Invalid email or password.";
            return Page();
        }

        var check = await _signIn.CheckPasswordSignInAsync(user, Password, lockoutOnFailure: true);
        if (!check.Succeeded)
        {
            Error = "Invalid email or password.";
            return Page();
        }

        await _signIn.SignInAsync(user, isPersistent: true);
        SignedIn = true;
        return Page();
    }

    private async Task LoadAsync()
    {
        SignedIn = User.Identity?.IsAuthenticated == true;
        if (string.IsNullOrWhiteSpace(UserCode))
            return;

        RequestView = await _devices.FindByUserCodeAsync(UserCode);
        if (RequestView == null)
            Error ??= "That code is not valid.";
        else if (!string.Equals(RequestView.Status, "Pending", StringComparison.Ordinal))
            Error ??= "That request is no longer waiting for approval.";
    }

    private async Task<bool> AllowAsync()
    {
        var ip = SaasLinks.ClientIp(HttpContext) ?? "unknown";
        if (await _limits.AllowApproveAsync(ip, HttpContext.RequestAborted))
            return true;

        Error = "Too many requests. Try again later.";
        await LoadAsync();
        return false;
    }

    private async Task<bool> AllowLookupAsync()
    {
        var ip = SaasLinks.ClientIp(HttpContext) ?? "unknown";
        if (await _limits.AllowLookupAsync(ip, HttpContext.RequestAborted))
            return true;

        Error = "Too many requests. Try again later.";
        return false;
    }

    private async Task<ApplicationUser?> FindByCodeEmailAsync()
    {
        var view = await _devices.FindByUserCodeAsync(UserCode);
        if (view == null)
            return null;
        return await _users.FindByEmailAsync(view.Email);
    }
}
