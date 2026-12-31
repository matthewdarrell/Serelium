using BudgetApp.Core.Common;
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
public class LoginModel : PageModel
{
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly UserManager<ApplicationUser> _users;
    private readonly IOptions<SaasOptions> _options;
    private readonly IAuditLog _audit;

    public LoginModel(
        SignInManager<ApplicationUser> signInManager,
        UserManager<ApplicationUser> users,
        IOptions<SaasOptions> options,
        IAuditLog audit)
    {
        _signInManager = signInManager;
        _users = users;
        _options = options;
        _audit = audit;
    }

    [BindProperty]
    public string UserName { get; set; } = string.Empty;

    [BindProperty]
    public string Password { get; set; } = string.Empty;

    [BindProperty]
    public bool RememberMe { get; set; } = true;

    public string? Error { get; set; }

    public string? ReturnUrl { get; set; }

    public bool SaasEnabled => _options.Value.Enabled;

    public bool ShowResend { get; set; }

    public string ResendEmail { get; set; } = string.Empty;

    public void OnGet(string? returnUrl = null)
    {
        ReturnUrl = returnUrl;
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        ReturnUrl = returnUrl;
        if (string.IsNullOrWhiteSpace(UserName) || string.IsNullOrWhiteSpace(Password))
        {
            Error = "Username and password are required.";
            return Page();
        }

        if (!_options.Value.Enabled)
            return await SignInByUserNameAsync(UserName.Trim());

        var login = UserName.Trim();
        ApplicationUser? user = null;
        if (login.Contains('@'))
            user = await _users.FindByEmailAsync(login);
        user ??= await _users.FindByNameAsync(login);

        if (user == null)
        {
            await WriteLoginAsync(AuditEventTypes.LoginFailed, null, null, "Login failed");
            Error = "Invalid username or password.";
            return Page();
        }

        if (await _users.IsLockedOutAsync(user))
        {
            await WriteLoginAsync(AuditEventTypes.LoginFailed, user, "Login failed");
            Error = "This account is locked. Ask the system admin to unlock it.";
            return Page();
        }

        var mustVerify = !_options.Value.SkipEmailVerification
            && !string.IsNullOrEmpty(user.Email)
            && !user.EmailConfirmed;
        if (!await _users.CheckPasswordAsync(user, Password))
        {
            await _users.AccessFailedAsync(user);
            await WriteLoginAsync(AuditEventTypes.LoginFailed, user, "Login failed");
            Error = await _users.IsLockedOutAsync(user)
                ? "This account is locked. Ask the system admin to unlock it."
                : "Invalid username or password.";
            if (mustVerify)
                ShowResendFor(user);
            return Page();
        }

        if (mustVerify)
        {
            await WriteLoginAsync(AuditEventTypes.LoginFailed, user, "Login failed");
            Error = "Invalid username or password.";
            ShowResendFor(user);
            return Page();
        }

        await _users.ResetAccessFailedCountAsync(user);
        var result = await _signInManager.PasswordSignInAsync(user, Password, RememberMe, lockoutOnFailure: true);
        if (result.Succeeded)
        {
            await WriteLoginAsync(AuditEventTypes.Login, user, "Login succeeded");
            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
                return LocalRedirect(returnUrl);
            return LocalRedirect("~/");
        }

        await WriteLoginAsync(AuditEventTypes.LoginFailed, user, "Login failed");
        Error = result.IsLockedOut
            ? "This account is locked. Ask the system admin to unlock it."
            : "Invalid username or password.";
        return Page();
    }

    private async Task<IActionResult> SignInByUserNameAsync(string userName)
    {
        var result = await _signInManager.PasswordSignInAsync(
            userName, Password, RememberMe, lockoutOnFailure: true);

        if (result.Succeeded)
        {
            if (!string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl))
                return LocalRedirect(ReturnUrl);
            return LocalRedirect("~/");
        }

        if (result.IsLockedOut)
            Error = "This account is locked. Ask the system admin to unlock it.";
        else
            Error = "Invalid username or password.";

        return Page();
    }

    private void ShowResendFor(ApplicationUser user)
    {
        ShowResend = true;
        ResendEmail = user.Email ?? string.Empty;
    }

    private Task WriteLoginAsync(string eventType, ApplicationUser user, string summary) =>
        WriteLoginAsync(eventType, user.WorkspaceId, user.Id, summary);

    private Task WriteLoginAsync(string eventType, int? workspaceId, string? userId, string summary) =>
        _audit.WriteAsync(new AuditEntry
        {
            EventType = eventType,
            WorkspaceId = workspaceId,
            ActorUserId = userId,
            Summary = summary,
            IpAddress = SaasLinks.ClientIp(HttpContext)
        });
}
