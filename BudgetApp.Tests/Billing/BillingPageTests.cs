using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BudgetApp.Core.Common;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Billing;

public class BillingPageTests
{
    [Fact]
    public async Task OwnerCheckout_UsesTheLocalTrial_AndPortalNeedsACustomer()
    {
        using var factory = new Api.SaasAppFactory();
        var user = await Api.ApiTestUsers.SeedAsync(factory, "bill-owner");
        var trialEnds = DateTime.UtcNow.AddDays(9);
        await SetAsync(factory, user, trialEnds, customerId: null, email: "owner-bill@example.com");

        using var client = factory.CreateBrowser();
        var login = await Api.SaasForms.LoginAsync(client, user.UserName, "Test-pass-1");
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);

        var page = await client.GetAsync("/billing");
        var html = await page.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("household", html, StringComparison.Ordinal);
        Assert.Contains("trialing", html, StringComparison.Ordinal);

        var checkout = await Api.SaasForms.PostPageAsync(client, "/billing?handler=Checkout", new Dictionary<string, string>());
        Assert.Equal(HttpStatusCode.Redirect, checkout.StatusCode);
        Assert.Equal("https://billing.test/checkout", checkout.Headers.Location?.ToString());
        var sent = Assert.Single(factory.Gateway.Checkouts);
        Assert.Equal(user.WorkspaceId, sent.WorkspaceId);
        Assert.Equal("price_fake_budget_saas", sent.PriceId);
        Assert.Equal("owner-bill@example.com", sent.OwnerEmail);
        Assert.Null(sent.ExistingCustomerId);
        Assert.Equal(trialEnds, sent.TrialEndsAt);
        Assert.StartsWith("https://localhost/billing?checkout=success", sent.SuccessUrl, StringComparison.Ordinal);
        Assert.Empty(factory.Gateway.Portals);

        var portal = await Api.SaasForms.PostPageAsync(client, "/billing?handler=Portal", new Dictionary<string, string>());
        Assert.Equal(HttpStatusCode.BadRequest, portal.StatusCode);
        Assert.Contains("no Stripe customer", await portal.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(factory.Gateway.Portals);
    }

    [Fact]
    public async Task MissingPrice_DoesNotCallStripe()
    {
        using var factory = new Api.SaasAppFactory { PriceId = "" };
        var user = await Api.ApiTestUsers.SeedAsync(factory, "bill-noprice");
        await SetAsync(factory, user, DateTime.UtcNow.AddDays(3), null, email: "noprice@example.com");
        using var client = factory.CreateBrowser();
        Assert.Equal(HttpStatusCode.Redirect, (await Api.SaasForms.LoginAsync(client, user.UserName, "Test-pass-1")).StatusCode);

        var checkout = await Api.SaasForms.PostPageAsync(client, "/billing?handler=Checkout", new Dictionary<string, string>());
        Assert.Equal(HttpStatusCode.BadRequest, checkout.StatusCode);
        Assert.Empty(factory.Gateway.Checkouts);
        Assert.Empty(factory.Gateway.Portals);
    }

    [Fact]
    public async Task Portal_OpensForTheExistingCustomer()
    {
        using var factory = new Api.SaasAppFactory();
        var user = await Api.ApiTestUsers.SeedAsync(factory, "bill-portal");
        await SetAsync(factory, user, DateTime.UtcNow.AddDays(1), "cus_portal", email: "portal@example.com");
        using var client = factory.CreateBrowser();
        Assert.Equal(HttpStatusCode.Redirect, (await Api.SaasForms.LoginAsync(client, user.UserName, "Test-pass-1")).StatusCode);

        var portal = await Api.SaasForms.PostPageAsync(client, "/billing?handler=Portal", new Dictionary<string, string>());
        Assert.Equal(HttpStatusCode.Redirect, portal.StatusCode);
        Assert.Equal("https://billing.test/portal", portal.Headers.Location?.ToString());
        Assert.Equal("cus_portal", Assert.Single(factory.Gateway.Portals).CustomerId);
    }

    [Fact]
    public async Task SystemAdmin_WhoIsNotTheOwner_CannotStartCheckout()
    {
        using var factory = new Api.SaasAppFactory();
        var owner = await Api.ApiTestUsers.SeedAsync(factory, "bill-real-owner");
        string adminName;
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var admin = new ApplicationUser
            {
                UserName = "bill-admin",
                WorkspaceId = owner.WorkspaceId,
                IsSystemAdmin = true
            };
            var created = await users.CreateAsync(admin, "Test-pass-1");
            Assert.True(created.Succeeded, string.Join("; ", created.Errors.Select(error => error.Description)));
            adminName = admin.UserName!;
        }

        using var client = factory.CreateBrowser();
        Assert.Equal(HttpStatusCode.Redirect, (await Api.SaasForms.LoginAsync(client, adminName, "Test-pass-1")).StatusCode);
        var page = await client.GetAsync("/billing");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("Only the workspace owner", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var checkout = await Api.SaasForms.PostPageAsync(client, "/billing?handler=Checkout", new Dictionary<string, string>());
        Assert.Equal(HttpStatusCode.Forbidden, checkout.StatusCode);
        Assert.Empty(factory.Gateway.Checkouts);
    }

    [Fact]
    public async Task ApiKey_SeesBillingStatus_AndCannotOpenCheckout()
    {
        using var factory = new Api.SaasAppFactory { PublicBaseUrl = "https://app.example.com" };
        var user = await Api.ApiTestUsers.SeedAsync(factory, "bill-agent");
        await SetAsync(factory, user, DateTime.UtcNow.AddDays(2), null, email: "agent@example.com");

        using var api = factory.CreateApi(user.ApiKey);
        var me = await api.GetStringAsync("/api/v1/me");
        using var meJson = JsonDocument.Parse(me);
        Assert.Equal(SubscriptionStatuses.Trialing, meJson.RootElement.GetProperty("subscriptionStatus").GetString());
        Assert.True(meJson.RootElement.GetProperty("writesAllowed").GetBoolean());
        Assert.False(meJson.RootElement.GetProperty("isSystemAdmin").GetBoolean());

        var billing = await api.GetStringAsync("/api/v1/billing");
        using var billingJson = JsonDocument.Parse(billing);
        Assert.Equal("household", billingJson.RootElement.GetProperty("plan").GetString());
        Assert.Equal(SubscriptionStatuses.Trialing, billingJson.RootElement.GetProperty("status").GetString());
        Assert.Equal("https://app.example.com/billing", billingJson.RootElement.GetProperty("manageUrl").GetString());
        Assert.DoesNotContain("cus_", billing, StringComparison.Ordinal);
        Assert.DoesNotContain("bgt_", billing, StringComparison.Ordinal);

        var page = await api.GetAsync("/billing");
        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
        Assert.Empty(factory.Gateway.Checkouts);
    }

    [Fact]
    public async Task GatedWorkspace_CanReadExportFeedback_AndMutationsAre402()
    {
        using var factory = new Api.SaasAppFactory();
        var user = await Api.ApiTestUsers.SeedAsync(factory, "gated-owner");
        var other = await Api.ApiTestUsers.SeedAsync(factory, "gated-other");
        await SetAsync(factory, user, DateTime.UtcNow.AddDays(2), null, email: "gated@example.com");
        await SetAsync(factory, other, DateTime.UtcNow.AddDays(2), null, email: "gated-other@example.com");

        using var client = factory.CreateApi(user.ApiKey);
        using var otherClient = factory.CreateApi(other.ApiKey);
        var account = await Api.ApiTestUsers.PostAsync<JsonElement>(otherClient, "/api/v1/accounts", new { type = "Checking", name = "OtherCash", balance = 10 });
        var ownAccount = await Api.ApiTestUsers.PostAsync<JsonElement>(client, "/api/v1/accounts", new { type = "Checking", name = "OwnCash", balance = 20 });

        await SetStatusAsync(factory, user.WorkspaceId, SubscriptionStatuses.Unpaid);

        var read = await client.GetAsync("/api/v1/accounts/" + ownAccount.GetProperty("id").GetInt32());
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);

        var foreign = await client.GetAsync("/api/v1/accounts/" + account.GetProperty("id").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        var create = await client.PostAsJsonAsync("/api/v1/expenses", new { });
        Assert.Equal(HttpStatusCode.PaymentRequired, create.StatusCode);
        Assert.Contains("Payment required", await create.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var feedback = await client.PostAsJsonAsync("/api/v1/feedback", new
        {
            type = "Bug",
            source = "Agent",
            title = "Billing",
            description = "The bill looks wrong."
        });
        Assert.Equal(HttpStatusCode.Created, feedback.StatusCode);

        using var me = JsonDocument.Parse(await client.GetStringAsync("/api/v1/me"));
        Assert.False(me.RootElement.GetProperty("writesAllowed").GetBoolean());
        Assert.False(me.RootElement.GetProperty("isSystemAdmin").GetBoolean());
    }

    [Fact]
    public async Task AdminApiKey_DoesNotBypassTheGate()
    {
        using var factory = new Api.SaasAppFactory();
        var admin = await Api.ApiTestUsers.SeedAsync(factory, "gated-admin", admin: true);
        await SetStatusAsync(factory, admin.WorkspaceId, SubscriptionStatuses.Unpaid);
        using var client = factory.CreateApi(admin.ApiKey);

        var create = await client.PostAsJsonAsync("/api/v1/categories", new { name = "Nope", type = "Flexible" });
        Assert.Equal(HttpStatusCode.PaymentRequired, create.StatusCode);
        using var me = JsonDocument.Parse(await client.GetStringAsync("/api/v1/me"));
        Assert.False(me.RootElement.GetProperty("isSystemAdmin").GetBoolean());
        Assert.False(me.RootElement.GetProperty("writesAllowed").GetBoolean());
    }

    private static async Task SetAsync(Api.SaasAppFactory factory, Api.ApiUser user, DateTime trialEnds, string? customerId, string? email)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var account = await users.FindByIdAsync(user.UserId);
        Assert.NotNull(account);
        account!.Email = email;
        account.EmailConfirmed = true;
        var updated = await users.UpdateAsync(account);
        Assert.True(updated.Succeeded, string.Join("; ", updated.Errors.Select(error => error.Description)));

        var workspace = await db.Workspaces.SingleAsync(item => item.Id == user.WorkspaceId);
        workspace.SubscriptionStatus = SubscriptionStatuses.Trialing;
        workspace.TrialEndsAt = trialEnds;
        workspace.StripeCustomerId = customerId;
        await db.SaveChangesAsync();
    }

    private static async Task SetStatusAsync(Api.SaasAppFactory factory, int workspaceId, string status)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var workspace = await db.Workspaces.SingleAsync(item => item.Id == workspaceId);
        workspace.SubscriptionStatus = status;
        workspace.GraceUntil = null;
        workspace.CurrentPeriodEnd = null;
        await db.SaveChangesAsync();
    }
}
