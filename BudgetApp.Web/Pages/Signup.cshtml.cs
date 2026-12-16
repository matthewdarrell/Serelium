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
public class SignupModel : PageModel
{
    private readonly ISaasAccountService _accounts;
    private readonly IOptions<SaasOptions> _options;

    public SignupModel(ISaasAccountService accounts, IOptions<SaasOptions> options)
    {
        _accounts = accounts;
        _options = options;
    }

    [BindProperty]
    public string Email { get; set; } = string.Empty;

    [BindProperty]
    public string Password { get; set; } = string.Empty;

    public string? Error { get; set; }
    public string? Message { get; set; }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var result = await _accounts.SignupAsync(
            Email,
            Password,
            SaasLinks.BaseUrl(Request, _options.Value),
            SaasLinks.ClientIp(HttpContext));

        if (!string.IsNullOrEmpty(result.ValidationError))
        {
            Error = result.ValidationError;
            return Page();
        }

        Message = SaasAccountCopy.CheckEmailToVerify;
        return Page();
    }
}
