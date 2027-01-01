using System.Net;
using System.Text.Json;
using BudgetApp.Web.Api.V1;

namespace BudgetApp.Tests.Api;

public class ApiOnboardingVersionTests
{
    [Fact]
    public async Task VersionHeaders_AppearOnDistinctApiRoutes()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "version-headers");
        using var keyed = ApiTestUsers.Client(factory, user.ApiKey);
        using var anonymous = ApiTestUsers.Client(factory, null);

        foreach (var path in new[]
        {
            "/api/v1/me",
            "/api/v1/accounts",
            "/api/v1/expenses",
            "/api/v1/bank-transactions",
            "/api/v1/spend-review"
        })
        {
            var response = await keyed.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            AssertVersionHeaders(response, "/api/v1/docs");
            Assert.False(response.Headers.Contains(ApiVersionInfo.UpdateAvailableHeader));
            Assert.False(response.Headers.Contains(ApiVersionInfo.NoticeHeader));
        }

        foreach (var path in new[] { "/api/v1/docs", "/api/v1/onboarding" })
        {
            var document = await anonymous.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, document.StatusCode);
            AssertVersionHeaders(document, "/api/v1/docs");
        }

        using var prefixed = factory.CreateClient(new() { AllowAutoRedirect = false });
        prefixed.DefaultRequestHeaders.TryAddWithoutValidation("X-Forwarded-Prefix", "/budget");
        var forwarded = await prefixed.GetAsync("/api/v1/docs");
        AssertVersionHeaders(forwarded, "/budget/api/v1/docs");

        var unauthorized = await anonymous.GetAsync("/api/v1/me");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        AssertVersionHeaders(unauthorized, "/api/v1/docs");
    }

    [Fact]
    public async Task StaleKnownVersion_AddsUpdateHeaders_CurrentVersionDoesNot()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "version-stale");
        using var stale = ApiTestUsers.Client(factory, user.ApiKey);
        stale.DefaultRequestHeaders.TryAddWithoutValidation(
            ApiVersionInfo.KnownDocsVersionHeader, "2026-12-20.1");

        var staleResponse = await stale.GetAsync("/api/v1/me");
        Assert.Equal(HttpStatusCode.OK, staleResponse.StatusCode);
        Assert.Equal("true", Header(staleResponse, ApiVersionInfo.UpdateAvailableHeader));
        var notice = Header(staleResponse, ApiVersionInfo.NoticeHeader);
        Assert.Contains("/api/v1/docs", notice);
        Assert.Contains("docs", notice, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain('\n', notice);

        using var current = ApiTestUsers.Client(factory, user.ApiKey);
        current.DefaultRequestHeaders.TryAddWithoutValidation(
            ApiVersionInfo.KnownDocsVersionHeader, ApiVersionInfo.DocsVersion);
        var currentResponse = await current.GetAsync("/api/v1/accounts");
        Assert.Equal(HttpStatusCode.OK, currentResponse.StatusCode);
        Assert.False(currentResponse.Headers.Contains(ApiVersionInfo.UpdateAvailableHeader));
        Assert.False(currentResponse.Headers.Contains(ApiVersionInfo.NoticeHeader));
        AssertVersionHeaders(currentResponse, "/api/v1/docs");
    }

    [Fact]
    public async Task DocsAndOnboardingAndMe_IncludeVersionAndChangelog()
    {
        using var factory = new BudgetApiFactory();
        using var anonymous = ApiTestUsers.Client(factory, null);

        var docsJson = await anonymous.GetStringAsync("/api/v1/docs");
        var onboardingJson = await anonymous.GetStringAsync("/api/v1/onboarding");
        Assert.Equal(docsJson, onboardingJson);

        using var doc = JsonDocument.Parse(docsJson);
        var root = doc.RootElement;
        Assert.Equal(ApiVersionInfo.DocsVersion, root.GetProperty("docsVersion").GetString());
        Assert.Equal(ApiVersionInfo.AppVersion, root.GetProperty("appVersion").GetString());
        Assert.False(root.TryGetProperty("onboardingVersion", out _));
        var versioning = root.GetProperty("versioning").GetString()!;
        Assert.Contains("global across the entire app", versioning);
        Assert.Contains("X-Serelium-Docs-Version", versioning);
        Assert.Contains("X-Serelium-Known-Docs-Version", versioning);
        Assert.Contains("changelog", versioning);

        var changelog = root.GetProperty("changelog");
        Assert.True(changelog.GetArrayLength() >= 3);
        var latest = changelog[0];
        Assert.Equal(ApiVersionInfo.DocsVersion, latest.GetProperty("version").GetString());
        Assert.False(string.IsNullOrWhiteSpace(latest.GetProperty("date").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(latest.GetProperty("summary").GetString()));
        Assert.Equal(JsonValueKind.Array, latest.GetProperty("newEndpoints").ValueKind);
        Assert.Equal(JsonValueKind.Array, latest.GetProperty("workflowChanges").ValueKind);
        var latestText = latest.GetRawText();
        Assert.Equal("2027-01-01.1", latest.GetProperty("version").GetString());
        Assert.Equal("2027-01-01.1", ApiVersionInfo.DocsVersion);
        Assert.Contains("X-API-Key", latestText);
        Assert.Contains("/mcp", latestText);
        Assert.Contains("oauth/device", latestText);

        var previousDocs = changelog[1].GetRawText();
        Assert.Equal("2026-12-30.1", changelog[1].GetProperty("version").GetString());
        Assert.Contains("custom connector", previousDocs);

        var previousText = changelog[2].GetRawText();
        Assert.Equal("2026-12-29.1", changelog[2].GetProperty("version").GetString());
        Assert.Contains("resolvedNextAmount", previousText);

        var connectorText = changelog[3].GetRawText();
        Assert.Equal("2026-12-27.2", changelog[3].GetProperty("version").GetString());
        Assert.Contains("financial connector", connectorText);
        Assert.DoesNotContain("Grok Bot", connectorText);
        Assert.Contains("untracked credit cards", connectorText);
        Assert.Contains("useDynamicAmount true", connectorText);
        Assert.Contains("StatementBalance or CurrentBalance", connectorText);
        Assert.Contains("minimum payments", connectorText);
        Assert.Contains("remaining debt", connectorText);

        var feedbackText = changelog[4].GetRawText();
        Assert.Equal("2026-12-27.1", changelog[4].GetProperty("version").GetString());
        Assert.Contains("always submit a feedback message", feedbackText);
        Assert.Contains("/api/v1/feedback", feedbackText);
        Assert.Contains("something goes wrong or they find a bug", feedbackText);
        Assert.Contains("type Bug and source Agent", feedbackText);

        var cardPaymentText = changelog[5].GetRawText();
        Assert.Equal("2026-12-26.2", changelog[5].GetProperty("version").GetString());
        Assert.Contains("useDynamicAmount", cardPaymentText);
        Assert.Contains("credit card", cardPaymentText);
        Assert.Contains("remaining debt", cardPaymentText);
        Assert.Contains("$0", cardPaymentText);

        var analysisText = changelog[6].GetRawText();
        Assert.Equal("2026-12-26.1", changelog[6].GetProperty("version").GetString());
        Assert.Contains("/api/v1/analysis", analysisText);
        Assert.Contains("itemType Loan", analysisText);
        Assert.Contains("endDate is before today", analysisText);

        var businessDayText = changelog[7].GetRawText();
        Assert.Equal("2026-12-25.2", changelog[7].GetProperty("version").GetString());
        Assert.Contains("DailySimpleBusinessDay", businessDayText);
        Assert.Contains("interestMethod", businessDayText);
        Assert.Contains("next business day", businessDayText);
        Assert.Contains("payoffBalance", businessDayText);

        var fixed365Text = changelog[8].GetRawText();
        Assert.Equal("2026-12-25.1", changelog[8].GetProperty("version").GetString());
        Assert.Contains("DailySimple365", fixed365Text);
        Assert.Contains("interestMethod", fixed365Text);
        Assert.Contains("29 February", fixed365Text);
        Assert.Contains("payoffBalance", fixed365Text);

        var lockText = changelog[9].GetRawText();
        Assert.Equal("2026-12-21.8", changelog[9].GetProperty("version").GetString());
        Assert.Contains("/api/v1/projections/lock", lockText);
        Assert.Contains("dateOverride", lockText);
        Assert.Contains("originalDate", lockText);
        Assert.Contains("occurrenceDate", lockText);

        var lookbackText = changelog[10].GetRawText();
        Assert.Contains("isPastDue", lookbackText);
        Assert.Contains("effectiveDate", lookbackText);
        Assert.Contains("proposed match", lookbackText);
        Assert.Contains("/api/v1/projections/skip", lookbackText);

        var ledgerText = changelog[11].GetRawText();
        Assert.Contains("/api/v1/projections/summaries", ledgerText);
        Assert.Contains("Initial row dated UTC today", ledgerText);
        Assert.Contains("nextOverdraftDate", ledgerText);

        var interestText = changelog[12].GetRawText();
        Assert.Contains("apy", interestText);
        Assert.Contains("accruesInterest", interestText);
        Assert.Contains("Interest", interestText);

        var windowText = changelog[13].GetRawText();
        Assert.Contains("days=30", windowText);
        Assert.Contains("effectiveDays", windowText);
        Assert.Contains("startDate", windowText);

        var prior = changelog[17];
        var priorText = prior.GetRawText();
        Assert.Contains("/api/v1/spend-review", priorText);
        Assert.Contains("/api/v1/spend-review/dismissals", priorText);
        Assert.Contains("/api/v1/bank-transactions/categories", priorText);
        Assert.Contains("category", priorText);
        Assert.Contains("merchant", priorText);
        Assert.Contains("offset", priorText);

        var markdown = await anonymous.GetStringAsync("/api/v1/docs?format=markdown");
        var onboardingMarkdown = await anonymous.GetStringAsync("/api/v1/onboarding?format=markdown");
        Assert.Equal(markdown, onboardingMarkdown);
        Assert.Contains("## Docs version", markdown);
        Assert.Contains("docsVersion: " + ApiVersionInfo.DocsVersion, markdown);
        Assert.Contains("appVersion: " + ApiVersionInfo.AppVersion, markdown);
        Assert.Contains("### Changelog", markdown);
        Assert.Contains("GET /api/v1/spend-review", markdown);
        Assert.Contains("X-Serelium-Docs-Version", markdown);
        Assert.Contains("always submit a feedback message", markdown);
        Assert.Contains("financial connector", markdown);
        Assert.Contains("2027-01-01.1", markdown);
        Assert.Contains("resolvedNextAmount", markdown);

        var user = await ApiTestUsers.SeedAsync(factory, "version-me");
        using var keyed = ApiTestUsers.Client(factory, user.ApiKey);
        using var me = JsonDocument.Parse(await keyed.GetStringAsync("/api/v1/me"));
        Assert.Equal(ApiVersionInfo.DocsVersion, me.RootElement.GetProperty("docsVersion").GetString());
        Assert.Equal(ApiVersionInfo.AppVersion, me.RootElement.GetProperty("appVersion").GetString());
        Assert.False(me.RootElement.TryGetProperty("onboardingVersion", out _));
        Assert.False(me.RootElement.TryGetProperty("changelog", out _));
    }

    private static void AssertVersionHeaders(HttpResponseMessage response, string docsUrl)
    {
        Assert.Equal(ApiVersionInfo.DocsVersion, Header(response, ApiVersionInfo.DocsVersionHeader));
        Assert.Equal(ApiVersionInfo.AppVersion, Header(response, ApiVersionInfo.AppVersionHeader));
        Assert.Equal(docsUrl, Header(response, ApiVersionInfo.DocsUrlHeader));
    }

    private static string Header(HttpResponseMessage response, string name)
    {
        Assert.True(response.Headers.TryGetValues(name, out var values), "missing " + name);
        return Assert.Single(values!);
    }
}
