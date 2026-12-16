using BudgetApp.Core.Common;
using BudgetApp.Core.Interfaces;
using BudgetApp.Web.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace BudgetApp.Web.Pages;

[AllowAnonymous]
public class ResetPasswordModel : PageModel
{
    private readonly ISaasAccountService _accounts;

    public ResetPasswordModel(ISaasAccountService accounts)
    {
        _accounts = accounts;
    }

    [BindProperty]
    public string UserId { get; set; } = string.Empty;

    [BindProperty]
    public string Token { get; set; } = string.Empty;

    [BindProperty]
    public string Password { get; set; } = string.Empty;

    public string? Error { get; set; }
    public string? Message { get; set; }

    public void OnGet(string? userId, string? token)
    {
        UserId = userId ?? string.Empty;
        Token = token ?? string.Empty;
        if (string.IsNullOrWhiteSpace(UserId) || string.IsNullOrWhiteSpace(Token))
            Error = SaasAccountCopy.LinkInvalid;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var result = await _accounts.ResetPasswordAsync(
            UserId,
            Token,
            Password,
            SaasLinks.ClientIp(HttpContext));

        if (result == SaasTokenResult.Success)
        {
            Message = SaasAccountCopy.PasswordUpdated;
            return Page();
        }

        Error = result == SaasTokenResult.PasswordRejected
            ? SaasAccountCopy.PasswordRulesFailed
            : SaasAccountCopy.LinkInvalid;
        return Page();
    }
}
