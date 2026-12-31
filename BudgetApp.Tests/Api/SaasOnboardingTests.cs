using System.Net;
using System.Text.Json;
using BudgetApp.Application.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Web.Api.V1;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

public class SaasOnboardingTests
{
    [Fact]
    public async Task FlagOff_OmitsTheHostedSection_EvenWhenAPublicUrlIsSet()
    {
        using var disabled = new SaasAppFactory
        {
            Enabled = false,
            PublicBaseUrl = "https://app.example.com"
        };
        using var client = disabled.CreateApi(null);
        var body = await client.GetStringAsync("/api/v1/onboarding");
        var markdown = await client.GetStringAsync("/api/v1/onboarding?format=markdown");
        using var json = JsonDocument.Parse(body);
        Assert.False(json.RootElement.TryGetProperty("hosted", out _));
        Assert.Equal("https://app.example.com", json.RootElement.GetProperty("baseUrl").GetString());
        Assert.DoesNotContain("/signup", body);
        Assert.DoesNotContain("subscriptionStatus", body);
        Assert.DoesNotContain("## Hosted service", markdown);
        Assert.Contains("ask the user to create an API key", json.RootElement.GetProperty("startHere").GetString());
        Assert.Contains("Always submit a feedback message", json.RootElement.GetProperty("startHere").GetString());
        Assert.Contains("financial connector", json.RootElement.GetProperty("startHere").GetString());
        Assert.Contains("such as Plaid", json.RootElement.GetProperty("financialConnections").GetProperty("overview").GetString());
        Assert.DoesNotContain("Grok Bot", body);
    }

    [Fact]
    public async Task FlagOn_UsesPublicBaseUrl_AndExplainsTheHostedService()
    {
        using var factory = new SaasAppFactory
        {
            PublicBaseUrl = "https://app.example.com",
            AuthPermitLimit = 10,
            AuthEmailPermitLimit = 5,
            ApiPermitLimit = 600
        };
        using var client = factory.CreateApi(null);
        var body = await client.GetStringAsync("/api/v1/onboarding");
        var markdown = await client.GetStringAsync("/api/v1/onboarding?format=markdown");
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;

        Assert.Equal("https://app.example.com", root.GetProperty("baseUrl").GetString());
        Assert.Equal("https://app.example.com/api/v1", root.GetProperty("apiBaseUrl").GetString());
        var hosted = root.GetProperty("hosted").GetRawText();
        foreach (var phrase in new[]
        {
            "https://app.example.com/signup",
            "https://app.example.com/verify-email",
            "https://app.example.com/forgot-password",
            "https://app.example.com/reset-password",
            "https://app.example.com/login",
            "https://app.example.com/billing",
            "https://app.example.com/api/v1/billing",
            "https://app.example.com/api-keys",
            "https://app.example.com/terms",
            "https://app.example.com/privacy",
            "Check your email to verify your account.",
            "trialing",
            "past_due",
            "402",
            "Payment required",
            "read-only until billing is active",
            "export",
            "403",
            "X-API-Key",
            "Authorization: Bearer",
            "BUDGET_API_KEY",
            "financial connector",
            "such as Plaid",
            "Do not ask them to link a bank inside this app",
            "credit card that is not tracked",
            "useDynamicAmount true",
            "StatementBalance or CurrentBalance",
            "minimum payments",
            "429",
            "Retry-After",
            "404",
            "/feedback",
            "DRAFT",
            "subscriptionStatus",
            "writesAllowed",
            "14 days",
            "7 days",
            "10 requests per 10 minutes",
            "5 per 60 minutes",
            "600 requests per 1 minute",
            "48 hours",
            "Customer Portal",
            "bgt_"
        })
        {
            Assert.Contains(phrase, hosted);
        }

        Assert.Contains("## Hosted service", markdown);
        Assert.Contains("## Why use this app", markdown);
        Assert.Contains("Always submit a feedback message", root.GetProperty("startHere").GetString());
        Assert.Contains("Always submit a feedback message", root.GetProperty("hosted").GetProperty("feedback").GetString());
        Assert.Contains("Always submit a feedback message", markdown);
        Assert.Contains("financial connector", root.GetProperty("startHere").GetString());
        Assert.Contains("such as Plaid", root.GetProperty("startHere").GetString());
        Assert.Contains("financial connector", root.GetProperty("hosted").GetProperty("financialConnections").GetString());
        Assert.Contains("such as Plaid", root.GetProperty("hosted").GetProperty("financialConnections").GetString());
        Assert.Contains("### Financial connections", markdown);
        Assert.Contains("credit card that is not tracked", markdown);
        Assert.Contains("### GET /api/v1/billing", markdown);
        Assert.DoesNotContain("/api/stripe/webhook", body);
        Assert.DoesNotContain("local-smoke", body);
        Assert.DoesNotContain("cus_", body);
        Assert.DoesNotContain("sk_test", body);
        Assert.DoesNotContain("whsec_", body);
        Assert.DoesNotContain("price_", body);
        Assert.Contains(OnboardingCatalog.Key("GET", "/api/v1/billing"), Routes(root));
    }

    [Fact]
    public async Task FlagOn_AnonymousAndValidKey_LeakNoTenantData()
    {
        const string email = "zz-hosted-onboard-9f3c@example.test";
        const string workspaceName = "ZZ Hosted Ledger 9f3c";
        const string stripeCustomer = "cus_leak_onboard_9f3c";
        const string stripeSubscription = "sub_leak_onboard_9f3c";
        using var factory = new SaasAppFactory { PublicBaseUrl = "https://app.example.com" };
        using var browser = factory.CreateBrowser();
        Assert.Equal(HttpStatusCode.OK, (await SaasForms.SignupAsync(browser, email)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(SaasForms.LinkPath(factory.Email, email, "/verify-email"))).StatusCode);

        string userId;
        int workspaceId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            var user = await db.Users.SingleAsync(item => item.Email == email);
            userId = user.Id;
            workspaceId = user.WorkspaceId;
            var workspace = await db.Workspaces.SingleAsync(item => item.Id == workspaceId);
            workspace.Name = workspaceName;
            workspace.StripeCustomerId = stripeCustomer;
            workspace.StripeSubscriptionId = stripeSubscription;
            await db.SaveChangesAsync();
        }

        string apiKey;
        string prefix;
        using (var scope = factory.Services.CreateScope())
        {
            var keys = scope.ServiceProvider.GetRequiredService<IApiKeyService>();
            var created = await keys.CreateAsync(userId, workspaceId, "onboard");
            apiKey = created.PlaintextKey;
            prefix = created.KeyPrefix;
        }

        using var anonymous = factory.CreateApi(null);
        var anon = await anonymous.GetStringAsync("/api/v1/onboarding");
        var anonMarkdown = await anonymous.GetStringAsync("/api/v1/onboarding?format=markdown");
        AssertNoTenant(anon, email, workspaceName, stripeCustomer, stripeSubscription, apiKey, prefix, userId);
        AssertNoTenant(anonMarkdown, email, workspaceName, stripeCustomer, stripeSubscription, apiKey, prefix, userId);
        using (var doc = JsonDocument.Parse(anon))
            Assert.False(doc.RootElement.TryGetProperty("connection", out _));

        using var authed = factory.CreateApi(apiKey);
        var body = await authed.GetStringAsync("/api/v1/onboarding");
        using var json = JsonDocument.Parse(body);
        var connection = json.RootElement.GetProperty("connection");
        var names = connection.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray();
        Assert.Equal(["keyValid", "workspaceId", "workspaceName"], names);
        Assert.Equal(workspaceId, connection.GetProperty("workspaceId").GetInt32());
        Assert.Equal(workspaceName, connection.GetProperty("workspaceName").GetString());
        Assert.DoesNotContain(email, body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(apiKey, body);
        Assert.DoesNotContain(prefix, body);
        Assert.DoesNotContain(stripeCustomer, body);
        Assert.DoesNotContain(stripeSubscription, body);
        Assert.DoesNotContain(userId, body);

        using var garbage = factory.CreateApi("bgt_garbage-hosted-9f3c");
        var garbageResponse = await garbage.GetAsync("/api/v1/onboarding");
        Assert.Equal(HttpStatusCode.OK, garbageResponse.StatusCode);
        var garbageBody = await garbageResponse.Content.ReadAsStringAsync();
        using var garbageJson = JsonDocument.Parse(garbageBody);
        Assert.False(garbageJson.RootElement.TryGetProperty("connection", out _));
        Assert.DoesNotContain("bgt_garbage-hosted-9f3c", garbageBody);
        Assert.DoesNotContain(workspaceName, garbageBody);
    }

    private static HashSet<string> Routes(JsonElement root)
    {
        var routes = new HashSet<string>();
        foreach (var route in root.GetProperty("apiReference").GetProperty("routes").EnumerateArray())
        {
            routes.Add(OnboardingCatalog.Key(
                route.GetProperty("method").GetString()!,
                route.GetProperty("path").GetString()!));
        }

        return routes;
    }

    private static void AssertNoTenant(
        string body,
        string email,
        string workspaceName,
        string stripeCustomer,
        string stripeSubscription,
        string apiKey,
        string prefix,
        string userId)
    {
        Assert.DoesNotContain(email, body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("zz-hosted-onboard-9f3c", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(workspaceName, body);
        Assert.DoesNotContain(stripeCustomer, body);
        Assert.DoesNotContain(stripeSubscription, body);
        Assert.DoesNotContain(apiKey, body);
        Assert.DoesNotContain(prefix, body);
        Assert.DoesNotContain(userId, body);
    }
}
