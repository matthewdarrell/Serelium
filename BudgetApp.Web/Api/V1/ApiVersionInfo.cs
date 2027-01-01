using System.Reflection;

namespace BudgetApp.Web.Api.V1;

/// <summary>
/// Global agent-facing versions. <see cref="DocsVersion"/> is one value for the
/// whole <c>/api/v1</c> surface, not a per-route version. Bump it when a new API or a
/// recommended workflow ships, and add a changelog row in the same change.
/// </summary>
public static class ApiVersionInfo
{
    public const string DocsVersion = "2027-01-01.1";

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
            Version = "2027-01-01.1",
            Date = "2027-01-01",
            Summary = "Assistants can start access themselves with a device-approval flow, receive an Agent-scoped key, and call the MCP server. Existing Owner keys keep working.",
            NewEndpoints =
            [
                "POST /api/v1/oauth/device",
                "POST /api/v1/oauth/token",
                "MCP Streamable HTTP at /mcp"
            ],
            WorkflowChanges =
            [
                "POST /api/v1/oauth/device with the person's email, your name, and the invite code when signup is invite-only. Show user_code and verification_uri_complete. Poll POST /api/v1/oauth/token. Store access_token once. Never ask the person to paste the key into chat.",
                "Prefer MCP at /mcp with Authorization: Bearer or X-API-Key. REST /api/v1 still works.",
                "Agent keys can read and edit budget data. They cannot list keys or read billing. Existing keys stay Owner-scoped and keep today's access."
            ]
        },
        new()
        {
            Version = "2026-12-30.1",
            Date = "2026-12-30",
            Summary = "Agent docs are written for any AI assistant. GET /api/v1/docs and GET /api/v1/openapi.json stay anonymous so an assistant can build a custom connector. Auth is the X-API-Key header. If the assistant has no bank connector, the user can enter balances or share a statement.",
            NewEndpoints = [],
            WorkflowChanges =
            [
                "Fetch GET /api/v1/docs and GET /api/v1/openapi.json with no key. Create a custom connector to Serelium and send the key as X-API-Key. Store the key in the assistant's secure credential store. Never paste it into chat.",
                "Call GET /api/v1/me to verify the key, then follow startHere.",
                "Prompt the user to connect accounts in the assistant's financial connector, such as Plaid. If there is no bank connector, the user can enter balances in Serelium or share a statement so the assistant can update them.",
                "When signup is invite-gated, the human needs the invite code. Complimentary billing does not ask for a card."
            ]
        },
        new()
        {
            Version = "2026-12-29.1",
            Date = "2026-12-29",
            Summary = "Transfer and analysis responses now include the next projected amount and date for a dynamic card payment. The stored amount field is unchanged.",
            NewEndpoints = [],
            WorkflowChanges =
            [
                "GET /api/v1/transfers, GET /api/v1/transfers/{id}, and the POST/PUT transfer responses add resolvedNextAmount and resolvedNextDate. For a transfer with useDynamicAmount true, those fields are the next occurrence from the same projection walk the forecast uses, including a legitimate $0 after the card is already paid. They are null when the transfer is not dynamic or the walk cannot resolve the next occurrence. amount remains the stored placeholder (usually 0) and is not rewritten.",
                "GET /api/v1/analysis items add the same resolvedNextAmount and resolvedNextDate, plus useDynamicAmount and dynamicAmountLabel (Statement balance or Current balance). When the next amount resolves, monthlyAmount and originalAmount use that projected occurrence, normalized monthly. When it does not resolve, the item still appears and the label is the fallback; do not treat a stored amount of 0 as the bill. Exempt categories stay out of allocated totals and the allocation bar.",
                "GET /api/v1/spend-review transferReview.stale budgetedAmount uses the resolved next amount for a dynamic transfer when the walk can resolve it."
            ]
        },
        new()
        {
            Version = "2026-12-27.2",
            Date = "2026-12-27",
            Summary = "Agent docs now tell agents to prompt users to connect financial accounts in the agent's connector, watch for untracked credit cards, and coach statement-balance versus carried-debt payoff setup.",
            NewEndpoints = [],
            WorkflowChanges =
            [
                "Prompt the user to sign in to and connect their financial accounts inside your AI assistant's financial connector (such as Plaid). Do not ask them to link a bank inside this app. startHere, financialConnections.overview, financialConnections.setup, quickStart, and hosted onboarding state this.",
                "Keep up with connected accounts during setup, the daily sync, and spend review / transferReview. If you start seeing recurring or repeated transfer or payment outflows to a credit card that is not tracked or connected yet, tell the user to add it: connect it in the financial connector and add it here.",
                "A regularly used card paid by statement balance is a CreditCard with a dynamic auto-payment transfer: useDynamicAmount true and dynamicAmountType StatementBalance or CurrentBalance. A card carrying a large balance on minimum payments is a payoff: coach the user to stop putting new charges on it, then either keep the CreditCard and create a larger fixed paydown transfer (each occurrence pays at most the remaining debt) or, if they will stop using it as a card, model the remaining debt as a Loan with a larger monthlyPayment. Confirm before creating the account, transfer, or loan, and do not keep both a card paydown and a loan for the same debt."
            ]
        },
        new()
        {
            Version = "2026-12-27.1",
            Date = "2026-12-27",
            Summary = "Agents are now required to always submit a feedback message to POST /api/v1/feedback when something goes wrong or they find a bug.",
            NewEndpoints = [],
            WorkflowChanges =
            [
                "Whenever something goes wrong or you find a bug — unexpected errors, failed calls, unexpected 4xx or 5xx responses, failed sync or match steps, wrong or conflicting numbers, or broken app behavior — always POST /api/v1/feedback, even if you worked around it. Use type Bug and source Agent, pick an appropriate severity, and put the endpoint, HTTP status, and reproduction details in context and description. Never include API keys, passwords, full account numbers, full card numbers, or SSNs.",
                "Also file user complaints and feature ideas. Use source User when the user raised the issue. startHere, feedback.when, feedback.submit, and rulesOfEngagement on GET /api/v1/docs and GET /api/v1/onboarding state this as an always rule."
            ]
        },
        new()
        {
            Version = "2026-12-26.2",
            Date = "2026-12-26",
            Summary = "Credit-card payment transfers no longer overpay: dynamic amounts floor at $0, fixed paydowns stop at the card's remaining debt, and useDynamicAmount requires a credit card as toAccountId.",
            NewEndpoints = [],
            WorkflowChanges =
            [
                "A dynamic CurrentBalance or StatementBalance transfer pays max(0, balance) of the card at that date. A card in credit (an overpayment or refund) projects a $0 payment on both sides instead of reversing money from the card back into the funding account.",
                "A fixed-amount transfer whose toAccountId is a credit card pays min(amount, remaining debt) on each occurrence, on both the funding-account debit and the card credit. Once the card reaches $0 debt, later occurrences project $0, and the final one is the partial payment that clears the card, so projected debt never goes negative and availableCredit never exceeds creditLimit because of the transfer. A locked side (POST /api/v1/projections/lock) is still honored at the locked amount. Fixed transfers into checking, savings, or loan accounts are unchanged.",
                "POST and PUT /api/v1/transfers with useDynamicAmount true now require toAccountId to be an existing credit card in the workspace. Any other toAccountId, or none, is 400 with a validation error on ToAccountId. Use a plain fixed transfer for a regular paydown. Existing dynamic transfers are not rewritten, but saving one again requires a credit card.",
                "Fixes outside the API surface: importing a JSON export now remaps a loan's paymentAccountId to the new account id, and cloning a plan now carries Loan skips and locks over to a cloned plan-only loan."
            ]
        },
        new()
        {
            Version = "2026-12-26.1",
            Date = "2026-12-26",
            Summary = "GET /api/v1/analysis now includes active loan payments under their loan category and leaves out expenses, incomes, and transfers whose endDate has passed.",
            NewEndpoints = [],
            WorkflowChanges =
            [
                "Each active loan (isActive, loanBalance > 0, monthlyPayment > 0, and no maturityDate before today) is one analysis item with itemType Loan, id set to the loan account id, description \"Loan payment\", and monthlyAmount equal to monthlyPayment (originalFrequency Monthly). It appears even when the loan has no paymentAccountId. In a plan the overlay applies, so a plan's monthlyPayment or isActive override and plan-only loans are reflected.",
                "The loan sits in the first active category named Loan Repayment, Loan, Loans, or Debt (case-insensitive, in that order) under that category's type. With none of those, analysis uses a synthetic Fixed category named Loan Repayment with categoryId 0. Loan projection rows use the same category order.",
                "A transfer whose toAccountId is an included loan is left out of analysis so the payment is not counted twice. Do not also keep the loan payment as an expense.",
                "Expenses, incomes, and transfers whose endDate is before today (UTC) no longer appear in analysis or its totals. An item ending today or later, or with no endDate, still appears. Items with a future startDate and one-time items are unchanged."
            ]
        },
        new()
        {
            Version = "2026-12-25.2",
            Date = "2026-12-25",
            Summary = "Loans accept interestMethod DailySimpleBusinessDay: actual/actual daily simple interest on payment dates that move to the next US business day (SoFi-style ACH AutoPay). Monthly, DailySimple, and DailySimple365 are unchanged.",
            NewEndpoints = [],
            WorkflowChanges =
            [
                "interestMethod on POST/PUT/PATCH /api/v1/accounts for a Loan now accepts Monthly, DailySimple, DailySimple365, DailySimpleBusinessDay, or null. DailySimpleBusinessDay counts days like DailySimple (1/365 or 1/366 of the calendar year each day falls in) and moves a scheduled payment that lands on a weekend or a US Federal Reserve bank holiday to the next business day. A Saturday holiday is observed the Friday before and a Sunday holiday the Monday after, so New Year's Day can be observed on 31 December. Any other value is 400.",
                "For that method the schedule, summary nextPayment and finalPayment, what-if, amortization, past rows, the accrued-interest estimate, the payoffBalance back-out, and the projection all use the shifted date, so they agree. Interest for a period accrues from the previous actual payment date (or startDate) to the shifted date. loanPaymentDay and firstPaymentDate remain the scheduled (contractual) days, and a shift never carries into the next month. Skip and lock a loan payment by its shifted date, which is the row's date.",
                "To move an existing loan, PATCH interestMethod to DailySimpleBusinessDay and re-send the balance. Existing loans keep their current method and results."
            ]
        },
        new()
        {
            Version = "2026-12-25.1",
            Date = "2026-12-25",
            Summary = "Loans accept interestMethod DailySimple365: daily simple interest on a fixed 365-day year. DailySimple (actual/actual) and Monthly (APR/12) are unchanged.",
            NewEndpoints = [],
            WorkflowChanges =
            [
                "interestMethod on POST/PUT/PATCH /api/v1/accounts for a Loan now accepts Monthly, DailySimple, DailySimple365, or null. DailySimple365 counts every day as 1/365, including 29 February, and never splits a period at January 1. Use it when a lender's schedule does not count leap-year days differently; DailySimple counts each day as 1/365 or 1/366 of its calendar year. Any other value is 400.",
                "Loan schedule, summary, what-if, amortization, projections, the accrued-interest estimate, and the payoffBalance back-out on PUT /api/v1/accounts/{id}/balance all use the loan's day count, so they agree. The payoff back-out for a Monthly or null loan stays actual/actual.",
                "To move an existing loan, PATCH interestMethod to DailySimple365 and re-send the balance. Existing loans keep their current method and results."
            ]
        },
        new()
        {
            Version = "2026-12-21.8",
            Date = "2026-12-21",
            Summary = "Lock one expense or income occurrence to its actual amount and/or actual payment day without changing the recurring item. Locked rows stay in the projection, and bank matching compares against the locked amount and day.",
            NewEndpoints = [],
            WorkflowChanges =
            [
                "POST /api/v1/projections/lock accepts itemType Expense and Income with amount, dateOverride (YYYY-MM-DD), or both. accountId may be omitted for Expense and Income; when sent it must be the item's own account. amount must be > 0. Transfer and Loan still require accountId and amount, and reject dateOverride. Before this release an Expense or Income lock dropped the occurrence like a skip.",
                "Projection rows add originalDate and occurrenceDate. date is the payment day. When a lock moves an occurrence, originalDate is the scheduled day; otherwise it is null. occurrenceDate is always the scheduled day: send it to skip, unskip, lock, and unlock. Locked expense and income rows have isLocked true and lockedAmount set to the amount in effect.",
                "The payment day decides the past-due buffer: a locked occurrence moved into today-7..today-1 is past due (effectiveDate today), moved to today or later is upcoming, and moved before today-7 drops out. Summaries, /balance, /overdraft, /forecast/overdrafts, /cash-flow, and dynamic card payments all use the locked amount and day.",
                "POST /api/v1/projections/unlock restores the scheduled amount and day; accountId is optional for Expense and Income. Skipping a locked occurrence turns it into a skip.",
                "POST /api/v1/bank-transactions/match compares a locked expense occurrence against its locked amount and its locked payment day (-7/+5 days). An applied match turns the lock into the skip; undoing that match removes it, so the occurrence returns at its scheduled amount and day."
            ]
        },
        new()
        {
            Version = "2026-12-21.7",
            Date = "2026-12-21",
            Summary = "Charges from the past 7 days that are not skipped or bank-matched count again as past-due rows applied on today, so a late bill is not dropped from the forecast. Every projection endpoint still agrees to the cent.",
            NewEndpoints = [],
            WorkflowChanges =
            [
                "Projection rows add isPastDue and effectiveDate. An expense, income, or transfer side dated today-7 through today-1 that is not skipped and has no applied or proposed bank match is listed right after the Initial row with isPastDue true, date kept at the scheduled day, and effectiveDate today. Every other row has effectiveDate equal to date. Release 2026-12-21.6 dropped those occurrences; they were expected but not yet posted, so it under-counted late bills.",
                "GET /api/v1/projections/summaries, /balance, /overdraft, /forecast/overdrafts, and /cash-flow apply past-due rows on today, the same as /projections/accounts/{id}. Overdraft dates use effectiveDate, so they are never in the past: a past-due bill that overdraws the account is flagged today.",
                "To clear a past-due row: run POST /api/v1/bank-transactions/match after ingesting the charge (an applied or proposed match removes it), or POST /api/v1/projections/skip with the row's date (its scheduled day). Rejecting a proposed match or undoing an applied one returns the occurrence to the buffer. Incomes and transfers have no bank matching, so skip them once they post; each transfer side can be skipped on its own.",
                "On a credit card a past-due charge raises debt on today, after any statement close in the past week, so a dynamic StatementBalance payment does not include it until the next statement and a CurrentBalance payment does."
            ]
        },
        new()
        {
            Version = "2026-12-21.6",
            Date = "2026-12-21",
            Summary = "Projection rows, summaries, projected balances, and overdraft checks now read one ledger that starts today, so they agree to the cent.",
            NewEndpoints = [],
            WorkflowChanges =
            [
                "GET /api/v1/projections/accounts and /projections/accounts/{id} start with the Initial row dated UTC today at the stored balance. They no longer list or re-apply occurrences from the previous 7 days, which are already in the stored balance. Before this release the rows ran low by the net of that week (for example a bill paid 3 days ago was subtracted again) while /projections/summaries was correct.",
                "GET /api/v1/projections/summaries is read off those same rows: projectedBalance is the last row's runningBalance, and the first and worst overdraft are the first and lowest rows below zero. An account already below zero today is now flagged with firstOverdraftDate today. A credit card with no limit reports projectedBalance 0, the same as its rows and /balance.",
                "GET /api/v1/projections/accounts/{id}/overdraft returns the summary's willOverdraft (the running balance goes below zero at any point in the window, not only at the end) and its firstOverdraftDate as nextOverdraftDate. /projections/cash-flow also starts today.",
                "A dynamic credit-card payment no longer counts a charge or payment from the previous 7 days on top of the stored currentBalance."
            ]
        },
        new()
        {
            Version = "2026-12-21.5",
            Date = "2026-12-21",
            Summary = "Checking and savings accounts can earn interest (apy), credit cards can opt in to carried-balance interest (accruesInterest + apr), and projections now post interest as Interest rows.",
            NewEndpoints = [],
            WorkflowChanges =
            [
                "Set apy (percent, 4.00 = 4.00% APY) and optional interestPostingDay (1-31, clamped to month-end, default last day of the month) on a Checking or Savings account with POST, PUT, or PATCH /api/v1/accounts. Interest compounds daily at (1 + APY)^(1/365) - 1 on each day's ending balance and posts monthly, rounded to cents. A balance at or below zero earns nothing.",
                "For a credit card that carries a balance, set accruesInterest true and apr (percent, 24.99 = 24.99% APR). Each day with debt accrues debt * APR / 365; the rounded total posts on interestPostingDay (default statementDay) and becomes debt that compounds in later cycles. Optional promoAprEndDate holds accrual at $0 through that date. accruesInterest defaults to false, so paid-in-full cards are unchanged.",
                "Projection rows now include type Interest (Interest earned on checking/savings, Interest charge on cards). GET /api/v1/projections/summaries adds projectedInterestEarned and projectedInterestCharged per account. Interest rows cannot be skipped or locked.",
                "PUT /api/v1/accounts/{id} keeps the stored interest fields when the body omits them. Use PATCH with an explicit null to clear apy, apr, interestPostingDay, or promoAprEndDate. All five interest fields are plan-overlay fields, so a what-if plan can try a different rate."
            ]
        },
        new()
        {
            Version = "2026-12-21.4",
            Date = "2026-12-21",
            Summary = "Spend review and the category audit accept a flexible lookback: days 1-730, or startDate/endDate, and report how much bank history actually exists.",
            NewEndpoints = [],
            WorkflowChanges =
            [
                "GET /api/v1/spend-review and GET /api/v1/bank-transactions/categories default to the same 90-day window when called with no parameters. Send days=30 for a recent check, days=180 or days=365 for a seasonal or annual check, or startDate and endDate (yyyy-MM-dd) for an explicit window. lookbackDays remains an alias of days on spend review. from and to remain aliases of startDate and endDate on the category audit.",
                "days must be 1-730. startDate after endDate, a span longer than 730 days, or days supplied together with both startDate and endDate is 400. If only startDate is sent, endDate defaults to UTC today. If only endDate is sent, startDate defaults to endDate minus (days ?? 90).",
                "Both responses add windowDays (requested span), earliestTransactionDate (oldest bank transaction in the workspace, or null), and effectiveDays (history that overlaps the requested window). Monthly averages, unbudgeted-category floors, and estimate drift scale to effectiveDays so a 365-day request on 90 days of Plaid history does not look like spend collapsed."
            ]
        },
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
