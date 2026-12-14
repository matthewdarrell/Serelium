using BudgetApp.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

public class AdminFeedbackPageTests
{
    [Fact]
    public async Task Page_IsAuthorizedForSystemAdmin_AndNavIsAdminOnly()
    {
        var root = RepoRoot();
        var pagePath = Path.Combine(root, "BudgetApp.Web", "Components", "Pages", "AdminFeedback.razor");
        var page = File.ReadAllText(pagePath);
        var nav = File.ReadAllText(Path.Combine(root, "BudgetApp.Web", "Components", "Layout", "NavMenu.razor"));

        Assert.Contains("@page \"/admin/feedback\"", page);
        Assert.Contains("@attribute [Authorize(Policy = AppPolicies.SystemAdmin)]", page);
        Assert.Contains("Workspace.IsSystemAdmin", page);
        Assert.Contains("ListForAdminAsync", page);
        Assert.Contains("UpdateForAdminAsync", page);
        Assert.DoesNotContain("ListAcrossWorkspacesAsync", page);
        Assert.DoesNotContain("FindAcrossWorkspacesAsync", page);

        var type = typeof(BudgetApp.Web.Components.Pages.AdminFeedback);
        var policies = type.GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true)
            .Cast<AuthorizeAttribute>()
            .Select(attribute => attribute.Policy)
            .ToList();
        Assert.Contains(AppPolicies.SystemAdmin, policies);

        var gate = nav.LastIndexOf("Workspace.IsSystemAdmin", StringComparison.Ordinal);
        var link = nav.IndexOf("admin/feedback", StringComparison.Ordinal);
        Assert.True(gate >= 0 && link > gate, "Feedback nav link must sit inside the system-admin block.");

        var razorFiles = Directory.GetFiles(Path.Combine(root, "BudgetApp.Web"), "*.razor", SearchOption.AllDirectories)
            .Where(path => File.ReadAllText(path).Contains("ListForAdminAsync", StringComparison.Ordinal)
                || File.ReadAllText(path).Contains("UpdateForAdminAsync", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .OrderBy(name => name)
            .ToArray();
        Assert.Equal(new[] { "AdminFeedback.razor" }, razorFiles);

        using var factory = new BudgetApiFactory();
        var provider = factory.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        var policy = await provider.GetPolicyAsync(AppPolicies.SystemAdmin);
        Assert.NotNull(policy);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "BudgetApp.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not find BudgetApp.sln from " + AppContext.BaseDirectory);
    }
}
