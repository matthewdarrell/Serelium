using System.Reflection;

namespace BudgetApp.Web.Api.V1;

/// <summary>
/// Global agent-facing versions. <see cref="DocsVersion"/> is one value for the
/// whole <c>/api/v1</c> surface, not a per-route version. Bump it when a new API or a
/// recommended workflow ships, and add a changelog row in the same change.
/// </summary>
public static class ApiVersionInfo
{
    public const string DocsVersion = "2026-12-21.3";

    public const string DocsVersionHeader = "X-Serelium-Docs-Version";
    public const string AppVersionHeader = "X-Serelium-App-Version";
    public const string DocsUrlHeader = "X-Serelium-Docs-Url";
    public const string KnownDocsVersionHeader = "X-Serelium-Known-Docs-Version";
    public const string UpdateAvailableHeader = "X-Serelium-Docs-Update-Available";
    public const string NoticeHeader = "X-Serelium-Docs-Notice";

    public static string AppVersion { get; } = ReadAppVersion();

    /// <summary>Newest first. The first row is the current docs release.</summary>
    public static IReadOnlyList<DocsChangelogEntry> Changelog { get; } =
    [
        new()
        {
            Version = "2026-12-21.3",
            Date = "2026-12-21",
            Summary = "Spend review transfer pairing, income staleness, micro-interest, and category coveredBy now follow the real-bank matching rules more tightly.",
            NewEndpoints = [],
            WorkflowChanges =
            [
                "transferReview pairs opposite-sign legs only when at least one side looks like a transfer, card payment, loan payment, or a transfer keyword. Two credit-card retail purchases or refunds never pair.",
                "A missing recurring transfer needs consistent occurrence amounts. Two Venmo deposits of very different sizes are not a finding.",
                "incomeReview.missingRecurring skips streams whose typical amount is under $10. Stale and drift checks for a budgeted Income look at statement credits, refunds, and TRANSFER_IN deposits, matching by name keyword or a repeating near-amount cadence.",
                "GET /api/v1/bank-transactions/categories coveredBy still rejects amount-only matches. A Fixed bill such as Model Y Lease covers Loan payments car payment when the alias or merchant matches and the occurrence amount is close."
            ]
        },
        new()
        {
            Version = "2026-12-21.2",
            Date = "2026-12-21",
            Summary = "GET /api/v1/spend-review now includes incomeReview and transferReview, those findings can be dismissed, and category coveredBy no longer attributes an expense from amount alone.",
            NewEndpoints = [],
            WorkflowChanges =
            [
                "Call GET /api/v1/spend-review and read incomeReview (missing recurring deposits, income drift, stale budgeted income) and transferReview (missing recurring transfers, transfer drift, stale budgeted transfers). Existing missingRecurring, unbudgetedCategories, and budgetDrift fields are unchanged.",
                "Paired opposite-sign transfer legs across linked accounts appear as one transfer finding with fromAccountId and toAccountId when both sides match.",
                "Dismiss an income or transfer finding with POST /api/v1/spend-review/dismissals using kind = findingType and targetKey = findingKey.",
                "GET /api/v1/bank-transactions/categories coveredBy lists an expense only for an alias, a full expense or merchant name match, or an Estimate category match. A similar dollar amount alone no longer attributes an unrelated Fixed bill."
            ]
        },
        new()
        {
            Version = "2026-12-21.1",
            Date = "2026-12-21",
            Summary = "Every /api/v1 response now carries a global docs version, GET /api/v1/docs aliases the agent document, and category coveredBy lists only expenses that actually cover that category.",
            NewEndpoints =
            [
                "GET /api/v1/docs"
            ],
            WorkflowChanges =
            [
                "Save docsVersion from GET /api/v1/docs, GET /api/v1/onboarding, or GET /api/v1/me. Every /api/v1 response includes X-Serelium-Docs-Version, X-Serelium-App-Version, and X-Serelium-Docs-Url.",
                "When that header differs from the saved version, or when a request sends a stale X-Serelium-Known-Docs-Version and the response includes X-Serelium-Docs-Update-Available: true, re-fetch GET /api/v1/docs and read changelog.",
                "GET /api/v1/onboarding remains available and returns the same document as GET /api/v1/docs.",
                "GET /api/v1/bank-transactions/categories coveredByExpenseIds and coveredByExpenseNames list only expenses whose name, description, or alias matches the category, or that cover a meaningful share of that category's charges. A single unrelated merchant or a loose substring no longer attributes the category."
            ]
        },
        new()
        {
            Version = "2026-12-20.1",
            Date = "2026-12-20",
            Summary = "Spend review, category audit, and bank-transaction drill-down shipped so an agent can see missing bills, unbudgeted categories, and collapsed merchant spend.",
            NewEndpoints =
            [
                "GET /api/v1/spend-review",
                "POST /api/v1/spend-review/dismissals",
                "GET /api/v1/spend-review/dismissals",
                "DELETE /api/v1/spend-review/dismissals/{id}",
                "GET /api/v1/bank-transactions/categories"
            ],
            WorkflowChanges =
            [
                "After ingest and match, call GET /api/v1/spend-review and confirm every suggested create or amount change with the user.",
                "Dismiss or snooze a finding with POST /api/v1/spend-review/dismissals.",
                "Call GET /api/v1/bank-transactions/categories to audit Plaid categories and collapsed merchants, then drill into raw rows with GET /api/v1/bank-transactions?category=&merchant=&offset=."
            ]
        }
    ];

    public static string LatestSummary => Changelog[0].Summary;

    public static string DocsPath(PathString pathBase)
    {
        var prefix = pathBase.HasValue ? pathBase.Value! : "";
        if (prefix == "/")
            prefix = "";
        return prefix + OnboardingCatalog.DocsPath;
    }

    public static string UpdateNotice(string docsPath) =>
        "Docs updated. Re-fetch GET " + docsPath + ". " + LatestSummary;

    public static bool IsStaleKnownVersion(string? knownVersion)
    {
        if (string.IsNullOrWhiteSpace(knownVersion))
            return false;
        return !string.Equals(knownVersion.Trim(), DocsVersion, StringComparison.Ordinal);
    }

    private static string ReadAppVersion()
    {
        var assembly = typeof(ApiVersionInfo).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational.IndexOf('+');
            return plus >= 0 ? informational[..plus] : informational;
        }

        return assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    }
}

public sealed class DocsChangelogEntry
{
    public string Version { get; init; } = "";
    public string Date { get; init; } = "";
    public string Summary { get; init; } = "";
    public IReadOnlyList<string> NewEndpoints { get; init; } = [];
    public IReadOnlyList<string> WorkflowChanges { get; init; } = [];
}
