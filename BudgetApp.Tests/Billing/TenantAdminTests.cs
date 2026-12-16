using System.Net;
using BudgetApp.Core.Common;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Billing;

public class TenantAdminTests
{
    [Fact]
    public async Task Admin_CanExtendTrialAndMarkComped_AndBothAreAudited()
    {
        using var factory = new Api.SaasAppFactory();
        var admin = await Api.ApiTestUsers.SeedAsync(factory, "tenant-admin", admin: true);
        using var client = factory.CreateBrowser();
        Assert.Equal(HttpStatusCode.Redirect, (await Api.SaasForms.LoginAsync(client, admin.UserName, "Test-pass-1")).StatusCode);

        var page = await client.GetAsync("/admin/tenants");
        var html = await page.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("tenant-admin", html, StringComparison.Ordinal);
        Assert.DoesNotContain("bgt_", html, StringComparison.Ordinal);

        var extend = await Api.SaasForms.PostPageAsync(client, "/admin/tenants?handler=Extend", new Dictionary<string, string>
        {
            ["WorkspaceId"] = admin.WorkspaceId.ToString(),
            ["Days"] = "10",
            ["Note"] = "courtesy"
        });
        Assert.Equal(HttpStatusCode.Redirect, extend.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            var workspace = await db.Workspaces.SingleAsync(item => item.Id == admin.WorkspaceId);
            Assert.Equal(SubscriptionStatuses.Trialing, workspace.SubscriptionStatus);
            Assert.NotNull(workspace.TrialEndsAt);
            Assert.True(workspace.TrialEndsAt > DateTime.UtcNow.AddDays(9));
            Assert.True(workspace.TrialEndsAt < DateTime.UtcNow.AddDays(11));
            var audit = await db.AuditEvents.SingleAsync(item => item.EventType == AuditEventTypes.AdminAction);
            Assert.Contains("courtesy", audit.Summary, StringComparison.Ordinal);
            Assert.DoesNotContain("bgt_", audit.Summary, StringComparison.Ordinal);
        }

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            var workspace = await db.Workspaces.SingleAsync(item => item.Id == admin.WorkspaceId);
            workspace.SubscriptionStatus = SubscriptionStatuses.PastDue;
            workspace.GraceUntil = DateTime.UtcNow.AddDays(2);
            workspace.StripeCustomerId = "cus_keep";
            workspace.StripeSubscriptionId = "sub_keep";
            await db.SaveChangesAsync();
        }

        var comped = await Api.SaasForms.PostPageAsync(client, "/admin/tenants?handler=Comped", new Dictionary<string, string>
        {
            ["WorkspaceId"] = admin.WorkspaceId.ToString(),
            ["Note"] = "friends and family"
        });
        Assert.Equal(HttpStatusCode.Redirect, comped.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            var workspace = await db.Workspaces.SingleAsync(item => item.Id == admin.WorkspaceId);
            Assert.Equal(SubscriptionStatuses.Active, workspace.SubscriptionStatus);
            Assert.Null(workspace.GraceUntil);
            Assert.Equal("cus_keep", workspace.StripeCustomerId);
            Assert.Equal("sub_keep", workspace.StripeSubscriptionId);
            Assert.Equal(2, await db.AuditEvents.CountAsync(item => item.EventType == AuditEventTypes.AdminAction));
        }
    }

    [Fact]
    public async Task Extend_LeavesActiveAndPastDue_AndRejectsANonAdmin()
    {
        using var factory = new Api.SaasAppFactory();
        var admin = await Api.ApiTestUsers.SeedAsync(factory, "tenant-admin-2", admin: true);
        var member = await Api.ApiTestUsers.SeedAsync(factory, "tenant-member");

        using (var scope = factory.Services.CreateScope())
        {
            var adminService = scope.ServiceProvider.GetRequiredService<ITenantAdminService>();
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                adminService.ExtendTrialAsync(member.WorkspaceId, 5, "nope", member.UserId));

            using var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            var active = await db.Workspaces.SingleAsync(item => item.Id == admin.WorkspaceId);
            active.SubscriptionStatus = SubscriptionStatuses.Active;
            active.StripeSubscriptionId = "sub_live";
            var due = await db.Workspaces.SingleAsync(item => item.Id == member.WorkspaceId);
            due.SubscriptionStatus = SubscriptionStatuses.PastDue;
            due.GraceUntil = DateTime.UtcNow.AddDays(1);
            await db.SaveChangesAsync();

            await adminService.ExtendTrialAsync(admin.WorkspaceId, 3, null, admin.UserId);
            await adminService.ExtendTrialAsync(member.WorkspaceId, 4, null, admin.UserId);
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                adminService.ExtendTrialAsync(member.WorkspaceId, 0, null, admin.UserId));
        }

        using var check = factory.Services.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<BudgetDbContext>();
        Assert.Equal(SubscriptionStatuses.Active, (await saved.Workspaces.SingleAsync(item => item.Id == admin.WorkspaceId)).SubscriptionStatus);
        var pastDue = await saved.Workspaces.SingleAsync(item => item.Id == member.WorkspaceId);
        Assert.Equal(SubscriptionStatuses.PastDue, pastDue.SubscriptionStatus);
        Assert.NotNull(pastDue.GraceUntil);
        Assert.NotNull(pastDue.TrialEndsAt);
    }

    [Fact]
    public async Task NonAdminAndApiKey_Get403_AnonymousIsChallenged()
    {
        using var factory = new Api.SaasAppFactory();
        var admin = await Api.ApiTestUsers.SeedAsync(factory, "tenant-admin-3", admin: true);
        var member = await Api.ApiTestUsers.SeedAsync(factory, "tenant-user");

        using (var api = factory.CreateApi(admin.ApiKey))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/admin/tenants")).StatusCode);
        }

        using (var browser = factory.CreateBrowser())
        {
            Assert.Equal(HttpStatusCode.Redirect, (await Api.SaasForms.LoginAsync(browser, member.UserName, "Test-pass-1")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync("/admin/tenants")).StatusCode);
        }

        using var anonymous = factory.CreateBrowser();
        var challenge = await anonymous.GetAsync("/admin/tenants");
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        Assert.Contains("/login", challenge.Headers.Location?.ToString(), StringComparison.Ordinal);
    }
}
