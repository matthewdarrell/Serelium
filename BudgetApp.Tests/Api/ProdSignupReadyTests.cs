using System.Net;
using System.Net.Http.Json;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Identity;
using BudgetApp.Web.Api;
using BudgetApp.Web.Api.V1;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

public class ProdSignupReadyTests
{
    [Fact]
    public async Task InviteSkipAndFreeBilling_LetAFamilyMemberSignInWithoutACardOrEmail()
    {
        using var factory = new SaasAppFactory
        {
            SignupInviteCode = "family-invite",
            SkipEmailVerification = true,
            BillingMode = "Free",
            PublicBaseUrl = "https://budget.example/budget"
        };
        using var client = factory.CreateBrowser();

        var missing = await SaasForms.SignupAsync(client, "sis@example.com");
        Assert.Contains(SaasAccountCopy.InviteRequired, await missing.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var wrong = await SaasForms.SignupAsync(client, "sis@example.com", inviteCode: "nope");
        Assert.Contains(SaasAccountCopy.InviteInvalid, await wrong.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var signup = await SaasForms.SignupAsync(client, "sis@example.com", inviteCode: "family-invite");
        var html = await signup.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, signup.StatusCode);
        Assert.Equal(SaasAccountCopy.AccountCreatedSignIn, SaasForms.SuccessAlert(html));
        Assert.Empty(factory.Email.Messages);

        var login = await SaasForms.LoginAsync(client, "sis@example.com", SaasForms.Password);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);

        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByEmailAsync("sis@example.com"))!;
        Assert.True(user.EmailConfirmed);
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var workspace = await db.Workspaces.SingleAsync(item => item.Id == user.WorkspaceId);
        Assert.Equal(SubscriptionStatuses.Active, workspace.SubscriptionStatus);
        db.SetWorkspaceContext(workspace.Id);
        var categories = await db.Categories.Select(item => item.Name).ToListAsync();
        Assert.Contains("Groceries", categories);
        Assert.Contains("Paycheck", categories);
        Assert.Contains("Loan Repayment", categories);

        var billing = await SaasForms.ReadPageAsync(client, "/billing");
        Assert.Contains("complimentary", billing, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Start checkout", billing, StringComparison.Ordinal);

        var created = await scope.ServiceProvider.GetRequiredService<IApiKeyService>()
            .CreateAsync(user.Id, user.WorkspaceId, "muse");
        using var api = factory.CreateApi(created.PlaintextKey);
        var accounts = await api.GetAsync("/api/v1/accounts");
        Assert.Equal(HttpStatusCode.OK, accounts.StatusCode);
        var write = await api.PostAsJsonAsync("/api/v1/accounts", new { type = "Checking", name = "Family cash", balance = 20 });
        Assert.Equal(HttpStatusCode.Created, write.StatusCode);
    }

    [Fact]
    public async Task TwoSignedUpWorkspaces_CannotReadOwnerOrEachOther()
    {
        using var factory = new SaasAppFactory { SkipEmailVerification = true, BillingMode = "Free" };
        using var ownerBrowser = factory.CreateBrowser();
        // Personal-style owner workspace already exists only after bootstrap; seed one explicitly.
        var owner = await ApiTestUsers.SeedAsync(factory, "owner-personal", admin: true);
        using var ownerApi = factory.CreateApi(owner.ApiKey);
        var ownerAccount = await ApiTestUsers.PostAsync<AccountResponse>(ownerApi, "/api/v1/accounts", new { type = "Checking", name = "OwnerSecretCash", balance = 999 });
        var ownerCategory = await ApiTestUsers.PostAsync<CategoryResponse>(ownerApi, "/api/v1/categories", new { name = "OwnerSecretCat", type = "Fixed" });

        using var aliceBrowser = factory.CreateBrowser();
        Assert.Equal(HttpStatusCode.OK, (await SaasForms.SignupAsync(aliceBrowser, "alice-ready@example.com")).StatusCode);
        using var bobBrowser = factory.CreateBrowser();
        Assert.Equal(HttpStatusCode.OK, (await SaasForms.SignupAsync(bobBrowser, "bob-ready@example.com")).StatusCode);

        var alice = await KeyForAsync(factory, "alice-ready@example.com");
        var bob = await KeyForAsync(factory, "bob-ready@example.com");
        using var aliceApi = factory.CreateApi(alice);
        using var bobApi = factory.CreateApi(bob);

        Assert.Equal(HttpStatusCode.NotFound, (await aliceApi.GetAsync($"/api/v1/accounts/{ownerAccount.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await aliceApi.GetAsync($"/api/v1/categories/{ownerCategory.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bobApi.GetAsync($"/api/v1/accounts/{ownerAccount.Id}")).StatusCode);

        var aliceCats = await aliceApi.GetStringAsync("/api/v1/categories");
        Assert.Contains("Groceries", aliceCats, StringComparison.Ordinal);
        Assert.DoesNotContain("OwnerSecretCat", aliceCats, StringComparison.Ordinal);
        var bobAccounts = await bobApi.GetStringAsync("/api/v1/accounts");
        Assert.DoesNotContain("OwnerSecretCash", bobAccounts, StringComparison.Ordinal);

        var aliceAccount = await ApiTestUsers.PostAsync<AccountResponse>(aliceApi, "/api/v1/accounts", new { type = "Checking", name = "AliceReadyCash", balance = 40 });
        Assert.Equal(HttpStatusCode.NotFound, (await bobApi.GetAsync($"/api/v1/accounts/{aliceAccount.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bobApi.PutAsJsonAsync($"/api/v1/accounts/{aliceAccount.Id}/balance", new { balance = 1 })).StatusCode);

        using var member = factory.CreateBrowser();
        Assert.Equal(HttpStatusCode.Redirect, (await SaasForms.LoginAsync(member, "alice-ready@example.com", SaasForms.Password)).StatusCode);
        foreach (var path in new[] { "/admin/users", "/admin/feedback", "/admin/tenants" })
        {
            var denied = await member.GetAsync(path);
            Assert.True(
                denied.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Redirect or HttpStatusCode.Found,
                path + " returned " + (int)denied.StatusCode);
            var deniedBody = await denied.Content.ReadAsStringAsync();
            Assert.DoesNotContain("OwnerSecret", deniedBody, StringComparison.Ordinal);
            Assert.DoesNotContain("New user", deniedBody, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task DocsOpenApiAndHeaders_AreAnonymousCleanAndAgentAgnostic()
    {
        using var factory = new SaasAppFactory
        {
            PublicBaseUrl = "https://budget.example/budget",
            BillingMode = "Free",
            SignupInviteCode = "family-invite",
            SkipEmailVerification = true
        };
        using var client = factory.CreateApi(null);

        var docs = await client.GetAsync("/api/v1/docs");
        var openapi = await client.GetAsync("/api/v1/openapi.json");
        Assert.Equal(HttpStatusCode.OK, docs.StatusCode);
        Assert.Equal(HttpStatusCode.OK, openapi.StatusCode);
        SaasForms.AssertHeaderAbsent(docs, "Server");
        SaasForms.AssertHeaderAbsent(docs, "X-Powered-By");

        var body = await docs.Content.ReadAsStringAsync();
        var spec = await openapi.Content.ReadAsStringAsync();
        foreach (var leak in new[] { "Grok Bot", "Matthew", "TheMallard", "Docker", "Caddy", "Postgres", "ddns", "homelab", "self-host", "Budget Manager" })
        {
            Assert.DoesNotContain(leak, body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(leak, spec, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("https://budget.example/budget", body, StringComparison.Ordinal);
        Assert.Contains("X-API-Key", body, StringComparison.Ordinal);
        Assert.Contains("custom connector", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("your AI assistant", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("such as Plaid", body, StringComparison.Ordinal);
        Assert.Contains("no bank connector", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("openapi.json", body, StringComparison.Ordinal);
        Assert.Contains("Serelium", spec, StringComparison.Ordinal);
        Assert.Contains("X-API-Key", spec, StringComparison.Ordinal);
        Assert.Equal("2027-01-01.1", ApiVersionInfo.DocsVersion);

        var prompt = ApiKeyPageCopy.ConnectPrompt(
            "https://budget.example/budget/api/v1/docs",
            "https://budget.example/budget/api/v1/openapi.json",
            "https://budget.example/budget/api/v1",
            "https://budget.example/budget/mcp",
            "https://budget.example/budget/device");
        Assert.Contains("https://budget.example/budget/api/v1/docs", prompt, StringComparison.Ordinal);
        Assert.Contains("X-API-Key", prompt, StringComparison.Ordinal);
        Assert.Contains("secure credential", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("GET https://budget.example/budget/api/v1/me", prompt, StringComparison.Ordinal);
        Assert.Contains("startHere", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("bgt_", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FindById_DoesNotReturnAnotherWorkspacesAccount()
    {
        using var factory = new BudgetApiFactory();
        var alice = await ApiTestUsers.SeedAsync(factory, "alice-find");
        var bob = await ApiTestUsers.SeedAsync(factory, "bob-find");
        using var aliceApi = ApiTestUsers.Client(factory, alice.ApiKey);
        var account = await ApiTestUsers.PostAsync<AccountResponse>(aliceApi, "/api/v1/accounts", new { type = "Checking", name = "AliceFind", balance = 12 });

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        db.SetWorkspaceContext(bob.WorkspaceId);
        Assert.Null(await db.Accounts.FirstOrDefaultAsync(item => item.Id == account.Id));
        var repo = new BudgetApp.Infrastructure.Repositories.AccountRepository(db);
        Assert.Null(await repo.GetByIdAsync(account.Id));
    }

    private static async Task<string> KeyForAsync(SaasAppFactory factory, string email)
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByEmailAsync(email))!;
        var created = await scope.ServiceProvider.GetRequiredService<IApiKeyService>()
            .CreateAsync(user.Id, user.WorkspaceId, email.Split('@')[0]);
        return created.PlaintextKey;
    }
}
