using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Identity;
using BudgetApp.Web.Api;
using BudgetApp.Web.Api.V1;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

public class ApiOnboardingTests
{
    private const string AccountName = "ZZ-ONBOARD-ACCT-9f3c";
    private const string ExpenseName = "ZZ-ONBOARD-EXP-9f3c";
    private const string Email = "zz-onboard-9f3c@example.test";
    private const string UserName = "zz-onboard-user-9f3c";
    private const string WorkspaceName = "Household Ledger 9f3c";

    [Fact]
    public async Task AnonymousGet_ReturnsTheDocument_AndHonorsPathBase()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);

        var response = await client.GetAsync("/api/v1/onboarding");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", MediaType(response));
        var body = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        foreach (var name in new[]
        {
            "baseUrl", "apiBaseUrl", "app", "auth", "apiReference",
            "financialConnections", "dailyRoutine", "rulesOfEngagement", "quickStart", "links",
            "spendReview", "categoryAudit", "docsVersion", "appVersion", "changelog", "versioning"
        })
        {
            Assert.True(root.TryGetProperty(name, out _), "missing " + name);
        }

        Assert.False(root.TryGetProperty("connection", out _));
        Assert.False(root.TryGetProperty("hosted", out _));
        Assert.DoesNotContain("/signup", body);
        Assert.DoesNotContain("subscriptionStatus", body);
        Assert.True(root.GetProperty("app").TryGetProperty("whatThisAppIs", out _));
        Assert.Equal("http://localhost", root.GetProperty("baseUrl").GetString());
        Assert.Equal("http://localhost/api/v1", root.GetProperty("apiBaseUrl").GetString());
        Assert.Contains("http://localhost/api-keys", body);
        Assert.Contains("$BUDGET_API_KEY", body);

        using var prefixed = factory.CreateClient(new() { AllowAutoRedirect = false });
        prefixed.DefaultRequestHeaders.TryAddWithoutValidation("X-Forwarded-Prefix", "/budget");
        prefixed.DefaultRequestHeaders.TryAddWithoutValidation("X-Forwarded-Proto", "https");
        var forwarded = await prefixed.GetFromJsonAsync<OnboardingDocument>("/api/v1/onboarding", ApiTestUsers.Json);
        Assert.NotNull(forwarded);
        Assert.Equal("https://localhost/budget", forwarded!.BaseUrl);
        Assert.Equal("https://localhost/budget/api/v1", forwarded.ApiBaseUrl);
        Assert.Contains("https://localhost/budget/api-keys", forwarded.QuickStart[0]);
        Assert.Null(forwarded.Connection);
    }

    [Fact]
    public async Task AnonymousAndGarbageKey_LeakNoWorkspaceData()
    {
        using var factory = new BudgetApiFactory();
        var user = await SeedHouseholdAsync(factory);
        var secrets = await KeyMaterialAsync(factory);

        using var anonymous = ApiTestUsers.Client(factory, null);
        var json = await anonymous.GetStringAsync("/api/v1/onboarding");
        var markdown = await anonymous.GetStringAsync("/api/v1/onboarding?format=markdown");
        AssertNoSecrets(json, user, secrets);
        AssertNoSecrets(markdown, user, secrets);
        Assert.DoesNotContain(WorkspaceName, json);
        Assert.DoesNotContain(WorkspaceName, markdown);
        using (var doc = JsonDocument.Parse(json))
        {
            Assert.False(doc.RootElement.TryGetProperty("connection", out _));
            var feedback = doc.RootElement.GetProperty("feedback").GetRawText();
            Assert.DoesNotContain(AccountName, feedback);
            Assert.DoesNotContain(ExpenseName, feedback);
            Assert.DoesNotContain(WorkspaceName, feedback);
            Assert.DoesNotContain(user.UserId, feedback);
        }
        Assert.DoesNotContain("## Connection", markdown);

        using var garbage = ApiTestUsers.Client(factory, "bgt_garbage-onboard-9f3c");
        var garbageResponse = await garbage.GetAsync("/api/v1/onboarding");
        Assert.Equal(HttpStatusCode.OK, garbageResponse.StatusCode);
        var garbageBody = await garbageResponse.Content.ReadAsStringAsync();
        using var garbageJson = JsonDocument.Parse(garbageBody);
        Assert.False(garbageJson.RootElement.TryGetProperty("connection", out _));
        Assert.DoesNotContain("bgt_garbage-onboard-9f3c", garbageBody);
        Assert.DoesNotContain(WorkspaceName, garbageBody);
        AssertNoSecrets(garbageBody, user, secrets);

        using var ignoredPlan = ApiTestUsers.Client(factory, null);
        ignoredPlan.DefaultRequestHeaders.TryAddWithoutValidation("X-Budget-Plan", "99999");
        var planned = await ignoredPlan.GetAsync("/api/v1/onboarding");
        Assert.Equal(HttpStatusCode.OK, planned.StatusCode);
    }

    [Fact]
    public async Task ValidKey_AddsWorkspaceNameAndIdOnly()
    {
        using var factory = new BudgetApiFactory();
        var user = await SeedHouseholdAsync(factory);
        var secrets = await KeyMaterialAsync(factory);
        using var client = ApiTestUsers.Client(factory, user.ApiKey);
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-Budget-Plan", "99999");

        var response = await client.GetAsync("/api/v1/onboarding");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);
        var connection = json.RootElement.GetProperty("connection");
        var names = connection.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray();
        Assert.Equal(["keyValid", "workspaceId", "workspaceName"], names);
        Assert.True(connection.GetProperty("keyValid").GetBoolean());
        Assert.Equal(user.WorkspaceId, connection.GetProperty("workspaceId").GetInt32());
        Assert.Equal(WorkspaceName, connection.GetProperty("workspaceName").GetString());
        AssertNoSecrets(body, user, secrets);
        Assert.Contains(WorkspaceName, body);
        Assert.DoesNotContain(user.ApiKey, body);
    }

    [Fact]
    public async Task StartHereWhyAndFeedback_LeadTheDocument()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);
        var body = await client.GetStringAsync("/api/v1/onboarding");
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;

        Assert.Equal("startHere", root.EnumerateObject().First().Name);
        var lines = root.GetProperty("startHere").GetString()!.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.InRange(lines.Length, 6, 14);
        var start = root.GetProperty("startHere").GetString()!;
        Assert.Contains("/api-keys", start);
        Assert.Contains("/me", start);
        Assert.Contains("bank-sync", start);
        Assert.Contains("financial connector", start);
        Assert.Contains("such as Plaid", start);
        Assert.DoesNotContain("Grok Bot", start);
        Assert.Contains("Do not ask them to link a bank inside this app", start);
        Assert.Contains("credit card that is not tracked yet", start);
        Assert.Contains("useDynamicAmount true", start);
        Assert.Contains("dynamicAmountType StatementBalance or CurrentBalance", start);
        Assert.Contains("minimum payments", start);
        Assert.Contains("confirm with the user before changing amounts or creating accounts", start);
        Assert.Contains("Rules of engagement", start);
        Assert.Contains("/feedback", start);
        Assert.Contains("Always submit a feedback message", start);
        Assert.Contains("type Bug and source Agent", start);
        Assert.Contains("whenever something goes wrong or you find a bug", start);

        var why = root.GetProperty("whyUseThisApp");
        Assert.Equal("Why use this app", why.GetProperty("title").GetString());
        Assert.Equal(5, why.GetProperty("bullets").GetArrayLength());
        var whyText = why.GetRawText();
        foreach (var phrase in new[]
        {
            "only shows what already happened",
            "does not know the plan",
            "which bills are due",
            "padded estimates",
            "should not be paid yet",
            "check bills off",
            "quietly go up",
            "6 months",
            "checking goes negative",
            "over its limit",
            "visible, undoable record",
            "expense amount history",
            "unskip",
            "undo",
            "summarizes spending",
            "runs a budget"
        })
        {
            Assert.Contains(phrase, whyText, StringComparison.OrdinalIgnoreCase);
        }

        var feedback = root.GetProperty("feedback");
        var feedbackText = feedback.GetRawText();
        foreach (var phrase in new[]
        {
            "API keys", "passwords", "full account numbers", "full card numbers", "SSNs", "last 4",
            "FeatureRequest", "source", "agentName", "severity",
            "New", "Triaged", "Planned", "Done", "WontFix",
            "Only the app admin changes status",
            "Always submit a feedback message",
            "type to Bug and source to Agent",
            "even if you worked around it",
            "4xx or 5xx",
            "failed sync or match",
            "conflicting numbers",
            "broken app behavior",
            "HTTP status",
            "reproduction details"
        })
        {
            Assert.Contains(phrase, feedbackText);
        }
        Assert.Contains("Always submit a feedback message", feedback.GetProperty("submit").GetString());
        Assert.Contains("Always submit a feedback message", feedback.GetProperty("when").GetString());

        var rules = root.GetProperty("rulesOfEngagement");
        var rulesText = rules.GetRawText();
        var quick = root.GetProperty("quickStart").GetRawText();
        Assert.Contains("/feedback", rulesText);
        Assert.Contains("/feedback", quick);
        Assert.StartsWith("Always submit a feedback message", rules[0].GetString());
        Assert.Contains("even if you worked around it", rules[0].GetString());
        Assert.Contains("type Bug and source Agent", rules[0].GetString());
        Assert.Contains("/spend-review", root.GetProperty("spendReview").GetRawText());
        Assert.Contains("/spend-review", root.GetProperty("dailyRoutine").GetRawText());
        Assert.Contains("/bank-transactions/categories", root.GetProperty("categoryAudit").GetRawText());
        Assert.Contains("/bank-transactions/categories", root.GetProperty("dailyRoutine").GetRawText());

        var markdown = await client.GetStringAsync("/api/v1/onboarding?format=markdown");
        var headings = markdown.Replace("\r\n", "\n").Split('\n').Where(line => line.StartsWith('#')).ToList();
        Assert.Equal("# Serelium agent onboarding", headings[0]);
        Assert.Equal("## Start here", headings[1]);
        Assert.Equal("## Docs version", headings[2]);
        Assert.Contains("## Why use this app", headings);
        Assert.Contains("## Feedback", headings);
        Assert.True(headings.IndexOf("## Why use this app") < headings.IndexOf("## Feedback"));
        Assert.Contains("only shows what already happened", markdown);
        Assert.Contains("full account numbers", markdown);
        Assert.Contains("SSNs", markdown);
        Assert.Contains("last 4", markdown);
        Assert.Contains("Always submit a feedback message", markdown);
        Assert.Contains("whenever something goes wrong or you find a bug", markdown);
        Assert.Contains("even if you worked around it", markdown);
        Assert.Contains("financial connector", markdown);
        Assert.Contains("such as Plaid", markdown);
        Assert.DoesNotContain("Grok Bot", markdown);
    }

    [Fact]
    public async Task DocsAndOnboarding_DescribeConnectorSignInUntrackedCardsAndCardCoaching()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);

        foreach (var path in new[] { "/api/v1/docs", "/api/v1/onboarding" })
        {
            var json = await client.GetStringAsync(path);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var start = root.GetProperty("startHere").GetString()!;
            var overview = root.GetProperty("financialConnections").GetProperty("overview").GetString()!;
            var setup = root.GetProperty("financialConnections").GetProperty("setup").GetRawText();
            var daily = root.GetProperty("financialConnections").GetProperty("dailyCycle").GetRawText();
            var quick = root.GetProperty("quickStart").GetRawText();
            var findings = root.GetProperty("spendReview").GetProperty("findings").GetString()!;

            foreach (var text in new[] { start, overview, setup, daily, quick })
            {
                Assert.Contains("financial connector", text);
                Assert.Contains("such as Plaid", text);
                Assert.DoesNotContain("Grok Bot", text);
            }

            Assert.Contains("Do not ask the user to link a bank inside this app", overview);
            Assert.Contains("Do not ask them to link a bank inside this app", start);
            Assert.Contains("Prompt the user to sign in to and connect their financial accounts", setup);
            Assert.Contains("credit card that is not tracked", overview);
            Assert.Contains("useDynamicAmount true", overview);
            Assert.Contains("dynamicAmountType StatementBalance or CurrentBalance", overview);
            Assert.Contains("minimum payments", overview);
            Assert.Contains("remaining debt", overview);
            Assert.Contains("monthlyPayment", overview);
            Assert.Contains("useDynamicAmount true and dynamicAmountType StatementBalance", setup);
            Assert.Contains("useDynamicAmount false", setup);
            Assert.Contains("min(amount, remaining debt)", setup);
            Assert.Contains("credit card that is not tracked or connected yet", daily);
            Assert.Contains("transferReview", findings);
            Assert.Contains("credit card that is not tracked or connected yet", findings);

            var markdown = await client.GetStringAsync(path + "?format=markdown");
            Assert.Contains("financial connector", markdown);
            Assert.Contains("such as Plaid", markdown);
        Assert.DoesNotContain("Grok Bot", markdown);
            Assert.Contains("Do not ask the user to link a bank inside this app", markdown);
            Assert.Contains("credit card that is not tracked", markdown);
            Assert.Contains("useDynamicAmount true", markdown);
            Assert.Contains("StatementBalance or CurrentBalance", markdown);
            Assert.Contains("minimum payments", markdown);
            Assert.Contains("remaining debt", markdown);
        }

        Assert.Equal(
            await client.GetStringAsync("/api/v1/docs"),
            await client.GetStringAsync("/api/v1/onboarding"));
        Assert.Equal(
            await client.GetStringAsync("/api/v1/docs?format=markdown"),
            await client.GetStringAsync("/api/v1/onboarding?format=markdown"));
    }

    [Fact]
    public async Task DocsAndOnboarding_RequireAlwaysSubmittingFeedbackForBugsAndErrors()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);

        foreach (var path in new[] { "/api/v1/docs", "/api/v1/onboarding" })
        {
            var json = await client.GetStringAsync(path);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var start = root.GetProperty("startHere").GetString()!;
            var submit = root.GetProperty("feedback").GetProperty("submit").GetString()!;
            var when = root.GetProperty("feedback").GetProperty("when").GetString()!;
            var firstRule = root.GetProperty("rulesOfEngagement")[0].GetString()!;

            foreach (var text in new[] { start, submit, when, firstRule })
            {
                Assert.Contains("Always submit a feedback message", text);
                Assert.Contains("/feedback", text);
            }

            Assert.Contains("type Bug and source Agent", start);
            Assert.Contains("whenever something goes wrong or you find a bug", start);
            Assert.Contains("unexpected errors", start);
            Assert.Contains("failed calls", start);
            Assert.Contains("conflicting numbers", start);
            Assert.Contains("type to Bug and source to Agent", submit);
            Assert.Contains("even if you worked around it", when);
            Assert.Contains("4xx or 5xx", when);
            Assert.Contains("failed sync or match", when);
            Assert.Contains("HTTP status", when);
            Assert.Contains("reproduction details", when);
            Assert.Contains("API keys", when);
            Assert.Contains("SSNs", when);
            Assert.Contains("even if you worked around it", firstRule);
            Assert.Contains("type Bug and source Agent", firstRule);

            var markdown = await client.GetStringAsync(path + "?format=markdown");
            Assert.Contains("Always submit a feedback message", markdown);
            Assert.Contains("type Bug and source Agent", markdown);
            Assert.Contains("whenever something goes wrong or you find a bug", markdown);
            Assert.Contains("even if you worked around it", markdown);
            Assert.Contains("4xx or 5xx", markdown);
            Assert.Contains("failed sync or match", markdown);
            Assert.Contains("HTTP status", markdown);
            Assert.Contains("reproduction details", markdown);
        }

        var docsJson = await client.GetStringAsync("/api/v1/docs");
        var onboardingJson = await client.GetStringAsync("/api/v1/onboarding");
        Assert.Equal(docsJson, onboardingJson);
        Assert.Equal(
            await client.GetStringAsync("/api/v1/docs?format=markdown"),
            await client.GetStringAsync("/api/v1/onboarding?format=markdown"));
    }

    [Fact]
    public async Task Markdown_IsServedForQueryAndAccept()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);

        var byQuery = await client.GetAsync("/api/v1/onboarding?format=markdown");
        Assert.Equal(HttpStatusCode.OK, byQuery.StatusCode);
        Assert.Equal("text/markdown", MediaType(byQuery));
        Assert.Contains("charset=utf-8", byQuery.Content.Headers.ContentType!.ToString(), StringComparison.OrdinalIgnoreCase);
        var markdown = await byQuery.Content.ReadAsStringAsync();
        foreach (var heading in new[]
        {
            "## App", "## Auth", "## API reference", "## Financial connections",
            "## Daily routine", "## Rules of engagement", "## Quick start", "## Links",
            "## Spend review",
            "## Category audit",
            "## Docs version"
        })
        {
            Assert.Contains(heading, markdown);
        }

        Assert.Contains(ApiKeyPageCopy.Route, markdown);
        Assert.Contains(ApiKeyPageCopy.PageTitle, markdown);
        Assert.Contains(ApiKeyPageCopy.CreateButton, markdown);
        Assert.Contains("### GET /api/v1/me", markdown);

        using var accept = factory.CreateClient(new() { AllowAutoRedirect = false });
        accept.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/markdown"));
        var byAccept = await accept.GetAsync("/api/v1/onboarding");
        Assert.Equal("text/markdown", MediaType(byAccept));
        Assert.Contains("## Quick start", await byAccept.Content.ReadAsStringAsync());

        using var forcedJson = factory.CreateClient(new() { AllowAutoRedirect = false });
        forcedJson.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/markdown"));
        var jsonOverride = await forcedJson.GetAsync("/api/v1/onboarding?format=json");
        Assert.Equal("application/json", MediaType(jsonOverride));

        var bad = await client.GetAsync("/api/v1/onboarding?format=xml");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task RouteCatalog_MatchesTheRouteTableInBothDirections()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);
        var body = await client.GetStringAsync("/api/v1/onboarding");
        using var json = JsonDocument.Parse(body);
        var served = new HashSet<string>();
        foreach (var route in json.RootElement.GetProperty("apiReference").GetProperty("routes").EnumerateArray())
        {
            var method = route.GetProperty("method").GetString()!;
            var path = route.GetProperty("path").GetString()!;
            Assert.True(served.Add(OnboardingCatalog.Key(method, path)), "duplicate catalog row " + method + " " + path);
        }

        var registered = RegisteredApiRoutes(factory);
        var missing = registered.Except(served).OrderBy(x => x).ToArray();
        var extra = served.Except(registered).OrderBy(x => x).ToArray();
        Assert.True(missing.Length == 0 && extra.Length == 0,
            "Missing from catalog: " + string.Join(", ", missing) + "\nNot a real route: " + string.Join(", ", extra));
        Assert.Contains(OnboardingCatalog.Key("GET", "/api/v1/onboarding"), served);
        Assert.Contains(OnboardingCatalog.Key("GET", "/api/v1/docs"), served);
        Assert.Contains(OnboardingCatalog.Key("GET", "/api/v1/billing"), served);
        Assert.DoesNotContain(OnboardingCatalog.Key("POST", "/api/stripe/webhook"), served);
        Assert.DoesNotContain(served, key => key.Contains("openapi", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(served, key => key.Contains("local-smoke", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task OnlyOnboardingIsAnonymous()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);
        var seenGet = new HashSet<string>();

        foreach (var endpoint in factory.Services.GetRequiredService<EndpointDataSource>().Endpoints)
        {
            if (endpoint is not RouteEndpoint route)
                continue;

            var path = OnboardingCatalog.NormalizePath(route.RoutePattern.RawText ?? "");
            if (!path.StartsWith("/api/v1", StringComparison.Ordinal) || path.EndsWith("/openapi.json", StringComparison.Ordinal))
                continue;

            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [];
            var anonymous = endpoint.Metadata.GetMetadata<IAllowAnonymous>() != null;
            var anonymousDocument = OnboardingCatalog.IsAnonymousDocument(path);
            Assert.Equal(anonymousDocument, anonymous);

            if (!anonymousDocument)
                Assert.NotNull(endpoint.Metadata.GetMetadata<IAuthorizeData>());

            if (!methods.Any(method => method.Equals("GET", StringComparison.OrdinalIgnoreCase)))
                continue;
            if (!seenGet.Add(path) || anonymousDocument)
                continue;

            var url = Regex.Replace(path, @"\{[^}]+\}", "1");
            var response = await client.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized,
                url + " returned " + (int)response.StatusCode);
        }

        Assert.NotEmpty(seenGet);
    }

    [Fact]
    public void KeyInstructions_MatchTheApiKeysPage()
    {
        var root = RepoRoot();
        var razor = File.ReadAllText(Path.Combine(root, "BudgetApp.Web", "Components", "Pages", "ApiKeys.razor"));
        var nav = File.ReadAllText(Path.Combine(root, "BudgetApp.Web", "Components", "Layout", "NavMenu.razor"));

        Assert.Contains("@page \"/api-keys\"", razor);
        Assert.Contains("ApiKeyPageCopy.PageTitle", razor);
        Assert.Contains("ApiKeyPageCopy.NewKeyHeading", razor);
        Assert.Contains("ApiKeyPageCopy.NameLabel", razor);
        Assert.Contains("ApiKeyPageCopy.WorkspaceLabel", razor);
        Assert.Contains("ApiKeyPageCopy.CreateButton", razor);
        Assert.Contains("ApiKeyPageCopy.RevokeButton", razor);
        Assert.Contains("ApiKeyPageCopy.CopyNow", razor);
        Assert.Contains("ApiKeyPageCopy.PageTitle", nav);
        Assert.Contains("ApiKeyPageCopy.NavIconClass", nav);
        Assert.Contains("href=\"api-keys\"", nav);

        Assert.Equal("/api-keys", ApiKeyPageCopy.Route);
        Assert.Equal("API Keys", ApiKeyPageCopy.PageTitle);
        Assert.Equal("bi-key", ApiKeyPageCopy.NavIconClass);
        Assert.Equal("New key", ApiKeyPageCopy.NewKeyHeading);
        Assert.Equal("Name", ApiKeyPageCopy.NameLabel);
        Assert.Equal("Workspace", ApiKeyPageCopy.WorkspaceLabel);
        Assert.Equal("Create key", ApiKeyPageCopy.CreateButton);
        Assert.Equal("Revoke", ApiKeyPageCopy.RevokeButton);
        Assert.Equal("Copy this key now.", ApiKeyPageCopy.CopyNow);
    }

    private static HashSet<string> RegisteredApiRoutes(BudgetApiFactory factory)
    {
        var routes = new HashSet<string>();
        foreach (var endpoint in factory.Services.GetRequiredService<EndpointDataSource>().Endpoints)
        {
            if (endpoint is not RouteEndpoint route)
                continue;

            var path = OnboardingCatalog.NormalizePath(route.RoutePattern.RawText ?? "");
            if (!path.StartsWith("/api/v1", StringComparison.Ordinal) || path.EndsWith("/openapi.json", StringComparison.Ordinal))
                continue;

            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
            if (methods == null)
                continue;

            foreach (var method in methods)
                routes.Add(OnboardingCatalog.Key(method, path));
        }

        return routes;
    }

    private static async Task<ApiUser> SeedHouseholdAsync(BudgetApiFactory factory)
    {
        var user = await ApiTestUsers.SeedAsync(factory, UserName);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            var workspace = await db.Workspaces.SingleAsync(w => w.Id == user.WorkspaceId);
            workspace.Name = WorkspaceName;
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var account = await users.FindByIdAsync(user.UserId);
            Assert.NotNull(account);
            account!.Email = Email;
            var updated = await users.UpdateAsync(account);
            Assert.True(updated.Succeeded, string.Join("; ", updated.Errors.Select(e => e.Description)));
            await db.SaveChangesAsync();
        }

        using var client = ApiTestUsers.Client(factory, user.ApiKey);
        var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new
        {
            name = "ZZ-ONBOARD-CAT-9f3c",
            type = "Fixed"
        });
        await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Checking",
            name = AccountName,
            balance = 10
        });
        await ApiTestUsers.PostAsync<RecurringItemResponse>(client, "/api/v1/expenses", new
        {
            name = ExpenseName,
            amount = 12,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = category.Id
        });
        return user;
    }

    private static async Task<(string Hash, string Prefix)> KeyMaterialAsync(BudgetApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IDbContextFactory<BudgetDbContext>>().CreateDbContext();
        await using (db)
        {
            var row = await db.ApiKeys.SingleAsync();
            return (row.KeyHash, row.KeyPrefix);
        }
    }

    private static void AssertNoSecrets(string body, ApiUser user, (string Hash, string Prefix) secrets)
    {
        Assert.DoesNotContain(AccountName, body);
        Assert.DoesNotContain(ExpenseName, body);
        Assert.DoesNotContain("ZZ-ONBOARD-CAT-9f3c", body);
        Assert.DoesNotContain(Email, body);
        Assert.DoesNotContain(UserName, body);
        Assert.DoesNotContain(user.UserId, body);
        Assert.DoesNotContain(secrets.Hash, body);
        Assert.DoesNotContain(secrets.Prefix, body);
    }

    private static string MediaType(HttpResponseMessage response) =>
        response.Content.Headers.ContentType?.MediaType ?? "";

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
