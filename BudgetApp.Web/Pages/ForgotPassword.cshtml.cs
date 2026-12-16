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
public class ForgotPasswordModel : PageModel
{
    private readonly ISaasAccountService _accounts;
    private readonly IOptions<SaasOptions> _options;

    public ForgotPasswordModel(ISaasAccountService accounts, IOptions<SaasOptions> options)
    {
        _accounts = accounts;
        _options = options;
    }

    [BindProperty]
    public string Email { get; set; } = string.Empty;

    public string? Message { get; set; }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await _accounts.RequestPasswordResetAsync(
            Email,
            SaasLinks.BaseUrl(Request, _options.Value),
            SaasLinks.ClientIp(HttpContext));
        Message = SaasAccountCopy.CheckEmailToReset;
        return Page();
    }
}
