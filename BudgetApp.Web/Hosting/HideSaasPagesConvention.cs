using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace BudgetApp.Web.Hosting;

/// <summary>
/// Drops the routes for SaaS-only pages so they are 404 when SaaS mode is off.
/// </summary>
public sealed class HideSaasPagesConvention : IPageRouteModelConvention
{
    public static readonly HashSet<string> ViewPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/Signup",
        "/VerifyEmail",
        "/ForgotPassword",
        "/ResetPassword",
        "/Terms",
        "/Privacy",
        "/Billing",
        "/Admin/Tenants"
    };

    /// <summary>Request paths that must 404 when SaaS mode is off. Login stays mapped.</summary>
    public static readonly string[] HiddenPaths =
    [
        "/signup",
        "/verify-email",
        "/forgot-password",
        "/reset-password",
        "/terms",
        "/privacy",
        "/billing",
        "/admin/tenants",
        "/api/stripe/webhook",
        "/api/local-smoke"
    ];

    public static bool IsHiddenPath(PathString path) =>
        HiddenPaths.Any(candidate => path.StartsWithSegments(candidate));

    public void Apply(PageRouteModel model)
    {
        if (ViewPaths.Contains(model.ViewEnginePath))
            model.Selectors.Clear();
    }
}
