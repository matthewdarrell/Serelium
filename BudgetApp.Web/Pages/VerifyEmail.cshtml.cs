using BudgetApp.Core.Common;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Interfaces;
using BudgetApp.Web.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace BudgetApp.Web.Pages;

[AllowAnonymous]
public class VerifyEmailModel : PageModel
{
    private readonly ISaasAccountService _accounts;
    private readonly IOptions<SaasOptions> _options;

    public VerifyEmailModel(ISaasAccountService accounts, IOptions<SaasOptions> options)
    {
        _accounts = accounts;
        _options = options;
    }

    [BindProperty]
    public string Email { get; set; } = string.Empty;

    public string? Error { get; set; }
    public string? Message { get; set; }

    public async Task<IActionResult> OnGetAsync(string? userId, string? token)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(token))
            return Page();

        var result = await _accounts.ConfirmEmailAsync(userId, token, SaasLinks.ClientIp(HttpContext));
        if (result == SaasTokenResult.Success)
            Message = SaasAccountCopy.EmailVerified;
        else
            Error = SaasAccountCopy.LinkInvalid;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await _accounts.ResendVerificationAsync(
            Email,
            SaasLinks.BaseUrl(Request, _options.Value),
            SaasLinks.ClientIp(HttpContext));
        Message = SaasAccountCopy.CheckEmailForVerification;
        return Page();
    }
}
