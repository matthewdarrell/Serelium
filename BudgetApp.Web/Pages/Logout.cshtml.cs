using BudgetApp.Infrastructure.Identity;
using BudgetApp.Web.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace BudgetApp.Web.Pages;

[Authorize]
[IgnoreAntiforgeryToken]
public class LogoutModel : PageModel
{
    private readonly SignInManager<ApplicationUser> _signInManager;

    public LogoutModel(SignInManager<ApplicationUser> signInManager)
    {
        _signInManager = signInManager;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await _signInManager.SignOutAsync();
        var path = HttpContext.Request.PathBase.HasValue && HttpContext.Request.PathBase.Value != "/"
            ? HttpContext.Request.PathBase.Value
            : "/";
        Response.Cookies.Delete(ActivePlanCookie.Name, new CookieOptions { Path = path });
        return LocalRedirect("~/login");
    }
}
