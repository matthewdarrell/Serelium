using System.Text.RegularExpressions;

namespace BudgetApp.Web.Api.V1;

/// <summary>
/// Every <c>/api/v1</c> route the app registers, except the generated OpenAPI document.
/// <c>ApiOnboardingTests</c> fails when this list and the route table disagree.
/// Add a route here in the same change that maps it.
/// </summary>
public static class OnboardingCatalog
{
    public const string OnboardingPath = "/api/v1/onboarding";
    public const string DocsPath = "/api/v1/docs";

    public static bool IsAnonymousDocument(string normalizedPath) =>
        normalizedPath == NormalizePath(OnboardingPath) || normalizedPath == NormalizePath(DocsPath);

    public static bool IsAnonymousApi(string normalizedPath) =>
        IsAnonymousDocument(normalizedPath)
        || normalizedPath == NormalizePath("/api/v1/oauth/device")
        || normalizedPath == NormalizePath("/api/v1/oauth/token");

    private const string AccountBody =
        "type: string required (Checking|Savings|CreditCard|Loan). name: string required max 100. description: string? max 500. " +
        "balance: decimal (cash on hand; on a card the server overwrites this with available credit). isActive: bool default true. " +
        "creditLimit: decimal? (null = no limit). currentBalance: decimal (card debt). statementBalance: decimal (frozen at last statement; do not send this on a bank balance sync). " +
        "lastStatementDate: date?. paymentDate: int 1-31 default 15 (card due day). statementDay: int 1-31 default 1. autoPay: bool. " +
        "fixedRemaining: decimal. flexibleRemaining: decimal. paymentsPending: decimal. " +
        "loanBalance: decimal (principal owed). monthlyPayment: decimal. interestRate: decimal 0-999.99. loanPaymentDay: int 1-31 default 1. " +
        "paymentAccountId: int? (loan funding account). originalAmount: decimal? >= 0 (optional original principal). " +
        "startDate: date? year 1970-2200 (optional). " +
        "firstPaymentDate: date? year 1970-2200 (optional; must be after startDate; when blank, the first payment is the payment day at least one full month after startDate; not a plan-overlay field). " +
        "maturityDate: date? year 1970-2200 (optional; on or after the first payment; the payment on this date is the last one and equals remaining principal plus that period's interest; not a plan-overlay field). " +
        "accruedInterest: decimal? >= 0 (interest already earned on the principal; not a plan-overlay field). " +
        "balanceAsOfDate: date? year 1970-2200 (when accruedInterest was measured; not a plan-overlay field). " +
        "interestMethod: string? Monthly, DailySimple, DailySimple365, or DailySimpleBusinessDay (null or Monthly = APR/12 each period; DailySimple = actual/actual, each day 1/365 or 1/366 of its calendar year; DailySimple365 = every day 1/365, including in a leap year, for lenders that use a fixed 365-day year; DailySimpleBusinessDay = actual/actual with each payment moved to the next US business day, for SoFi-style ACH AutoPay loans; not a plan-overlay field). " +
        "apy: decimal? 0-100 (Checking or Savings; percent, 4.00 = 4.00% APY; null or 0 earns nothing). " +
        "accruesInterest: bool? (CreditCard; default false = paid in full, no interest even when apr is set). " +
        "apr: decimal? 0-100 (CreditCard; percent, 24.99 = 24.99% APR; used only when accruesInterest is true). " +
        "interestPostingDay: int? 1-31 (Checking, Savings, or CreditCard; clamped to month-end; null = last day of the month for a deposit, statementDay for a card). " +
        "promoAprEndDate: date? (CreditCard; no interest accrues on or before this date). " +
        "The five interest fields are plan-overlay fields. PUT keeps their stored values when omitted.";

    private const string ExpenseBody =
        "name: string required max 100. description: string? max 500. amount: decimal (positive magnitude). startDate: date required. endDate: date?. " +
        "frequency: string? (Daily|Weekly|Biweekly|Monthly|Quarterly|Semiannually|Yearly|Annually, or empty for one-time). " +
        "frequencyInterval: int? >= 1 (null or 1 = the base frequency; Weekly + 3 = every 3 weeks). expenseType: string? max 20 (a label, not amountPolicy). " +
        "autoPay: bool. categoryId: int required. paymentAccountId: int?. isActive: bool default true. " +
        "amountPolicy: string? (Fixed|Estimate|Unset). matchAlias: string? max 200, fragments separated by |.";

    private const string IncomeBody =
        "name: string required max 100. description: string? max 500. amount: decimal (positive). startDate: date required. endDate: date?. " +
        "frequency: string?. frequencyInterval: int? >= 1. autoPay: bool (stored as IsAutoPay). categoryId: int required. depositAccountId: int?. isActive: bool default true.";

    private const string TransferBody =
        "name: string required max 100. description: string? max 500. amount: decimal (positive magnitude). startDate: date required. endDate: date?. " +
        "frequency: string?. frequencyInterval: int? >= 1. notes: string? max 500. autoPay: bool (stored as IsAutoPay). " +
        "useDynamicAmount: bool (true requires toAccountId to be a credit card, else 400). dynamicAmountType: string? (CurrentBalance|StatementBalance, required when useDynamicAmount is true). " +
        "categoryId: int required. fromAccountId: int?. toAccountId: int?. isActive: bool default true.";

    private const string CategoryBody =
        "name: string required max 50. type: string required (Fixed|Flexible|Savings|Investing|Exempt|Income). description: string? max 500. color: string? max 20. isActive: bool default true.";

    private const string PlanBody = "name: string required max 100. description: string? max 500. PUT renames only; description is set by create and clone.";

    private const string OccurrenceBody =
        "itemType: string required (Expense|Income|Transfer|Loan). itemId: int required (the loan account id when itemType is Loan). " +
        "occurrenceDate: required. YYYY-MM-DD or a full ISO timestamp (Z or an offset). A date-only value is that calendar day, stored at 00:00 UTC, with no timezone shift. " +
        "occurrenceDate is always the scheduled day: send a projection row's occurrenceDate (originalDate when a lock moved it, otherwise date). " +
        "accountId: int? (transfer side; omit to skip both sides of a transfer or a loan payment; required for Transfer and Loan lock and unlock; optional for Expense and Income, and when sent it must be the item's own account). reason: string? max 500. " +
        "amount: decimal? > 0 (lock only; required for Transfer and Loan). dateOverride: YYYY-MM-DD? (lock only, Expense and Income only: the actual payment day). An Expense or Income lock needs amount, dateOverride, or both. " +
        "A loan skip removes both sides of that date. A loan lock replaces both sides with that amount and does not re-amortize later payments. Unlock must repeat the accountId that was stored for a transfer or loan.";

    private const string DismissalBody =
        "kind: string required (Merchant|Category|Drift|Income|IncomeDrift|IncomeStale|Transfer|TransferDrift|TransferStale). targetKey: string? max 200 (the findingKey from the review). " +
        "expenseId: int? (Drift). incomeId: int? (IncomeDrift or IncomeStale). transferId: int? (TransferDrift or TransferStale). snoozeUntil: timestamp? (omit or null for a permanent dismiss; a future UTC time snoozes until then). reason: string? max 500.";

    private const string IngestBody =
        "transactions: array required, max 1000. Each item: providerTxnId: string required max 128. providerAccountId: string? max 128. " +
        "accountId: int? (real-budget account in this workspace). date: date required. amount: decimal (negative = money out). " +
        "name: string required max 500. merchantName: string? max 200. categoryPrimary: string? max 100. categoryDetailed: string? max 200. pending: bool.";

    public static IReadOnlyList<OnboardingRoute> Routes { get; } = Build();

    public static string Key(string method, string path) =>
        method.Trim().ToUpperInvariant() + " " + NormalizePath(path);

    public static string NormalizePath(string path)
    {
        var text = path.Trim();
        if (text.Length == 0)
            return text;
        if (!text.StartsWith('/'))
            text = "/" + text;
        if (text.Length > 1)
            text = text.TrimEnd('/');
        return Constraint.Replace(text, "{$1}").ToLowerInvariant();
    }

    private static readonly Regex Constraint = new(@"\{([^}:]+):[^}]+\}", RegexOptions.Compiled);

    private static OnboardingRoute[] Build()
    {
        OnboardingRoute R(string method, string path, string summary, string query, string body, string responses, string auth = "apiKey") =>
            new(method, "/api/v1" + path, summary, auth, query, body, responses);

        return
        [
            R("GET", "/docs",
                "How a new agent learns the app, asks the user for an API key, prompts the user to connect financial accounts in the agent's connector, and keeps bank data current. Same document as GET /api/v1/onboarding. No user data. Includes the global docsVersion, appVersion, and changelog.",
                "format: json (default) or markdown. Accept: text/markdown also selects markdown. The query wins.",
                "none",
                "200 JSON, or 200 text/markdown; charset=utf-8. Unknown format is 400. Never 401. A valid key adds connection { keyValid, workspaceId, workspaceName } only. Body includes docsVersion, appVersion, versioning, and changelog (newest first).",
                "none"),
            R("GET", "/onboarding",
                "Alias of GET /api/v1/docs. Same JSON and Markdown negotiation and optional X-API-Key behavior. Kept so existing agents never break.",
                "format: json (default) or markdown. Accept: text/markdown also selects markdown. The query wins.",
                "none",
                "200 JSON, or 200 text/markdown; charset=utf-8. Unknown format is 400. Never 401. A valid key adds connection { keyValid, workspaceId, workspaceName } only. Body includes docsVersion, appVersion, versioning, and changelog (newest first).",
                "none"),
            R("POST", "/oauth/device",
                "Start assistant access. Send the person's email, your name, and the invite code when signup is invite-only. Returns device_code, user_code, verification_uri, verification_uri_complete, expires_in, and interval. Nothing is created until the person approves. Rate-limited per IP and per email.",
                "none",
                "email: string required. agentName: string? max 100. inviteCode: string? required when signup is invite-only.",
                "200 device authorization response. 400 on a bad email or invite code. 429 when rate limited.",
                "none"),
            R("POST", "/oauth/token",
                "Poll for the scoped API key. Send grant_type urn:ietf:params:oauth:grant-type:device_code and device_code. While the person has not decided, error is authorization_pending. Polling faster than interval returns slow_down. Denial is access_denied. Expiry is expired_token. After approval the key is returned once as access_token. A second poll is invalid_grant.",
                "none",
                "grant_type and device_code, as form fields or JSON.",
                "200 { access_token, token_type, scope } once. 400 { error, interval } otherwise.",
                "none"),

            R("GET", "/me",
                "Who this key acts as: the current owner of the key's workspace. isSystemAdmin is always false.",
                "none. Header X-Budget-Plan selects the plan reported as activePlanId.",
                "none",
                "200 { userId, userName, workspaceId, isSystemAdmin, isWorkspaceOwner, activePlanId, activePlanName, docsVersion, appVersion }. docsVersion is the global agent docs version, the same value as X-Serelium-Docs-Version."),
            R("GET", "/billing",
                "Read-only billing status for this key's workspace. Checkout and the customer portal stay on the signed-in Billing page.",
                "none",
                "none",
                "200 { status, trialEndsAt, graceUntil, plan, writesAllowed, manageUrl } when SaaS mode is on. 404 when SaaS mode is off. manageUrl is the Billing page for the owner. 401 without a key."),
            R("GET", "/api-keys",
                "Keys for this key's workspace only. Never returns plaintext.",
                "none",
                "none",
                "200 array of { id, workspaceId, workspaceName, createdByUserId, createdByUserName, name, keyPrefix, createdDate, lastUsedAt, revokedAt }."),
            R("POST", "/api-keys",
                "Always forbidden. Create keys on the signed-in API Keys page.",
                "none",
                "ignored",
                "403 ProblemDetails, even for a valid key."),
            R("DELETE", "/api-keys/{id}",
                "Always forbidden, including an unknown id. Revoke on the signed-in API Keys page.",
                "none",
                "none",
                "403 ProblemDetails."),

            R("GET", "/accounts",
                "Every account in the workspace: checking, savings, credit card, and loan. Interest fields: apy and interestPostingDay on checking/savings; accruesInterest, apr, interestPostingDay, and promoAprEndDate on cards; effectiveInterestPostingDay is the day interest actually posts, or null when the account accrues none.",
                "none",
                "none",
                "200 account array."),
            R("GET", "/accounts/{id}",
                "One account. 404 outside this workspace.",
                "none",
                "none",
                "200 account, or 404."),
            R("POST", "/accounts",
                "Create an account. Type cannot be changed later. Confirm with the user first. A regularly used card is a CreditCard. A carried-debt card the user will stop using can be modeled as a Loan instead.",
                "none",
                AccountBody,
                "201 account and Location. 400 if type is unknown or paymentAccountId is missing."),
            R("PUT", "/accounts/{id}",
                "Replace editable account fields. Type cannot change. Card balance is rewritten to available credit. Loan balance is rewritten to -loanBalance. Omitted interest fields (apy, accruesInterest, apr, interestPostingDay, promoAprEndDate) keep their stored values; send apy or apr 0, or accruesInterest false, to stop interest.",
                "none",
                AccountBody,
                "200 account, 404, or 400."),
            R("PATCH", "/accounts/{id}",
                "Change only JSON properties that are present. Explicit null clears a nullable field (including apy, apr, interestPostingDay, and promoAprEndDate; accruesInterest cannot be null). Type cannot change. A plan-context body that includes originalAmount, startDate, accruedInterest, balanceAsOfDate, interestMethod, firstPaymentDate, or maturityDate is 400: set those on the real loan.",
                "none",
                "Any subset of the POST body. See gotchas for nulls.",
                "200 account, 404, or 400."),
            R("PUT", "/accounts/{id}/balance",
                "Update the reported balance through AccountBalanceRules. Cash: balance. Card: currentBalance (and statementBalance only when you mean the frozen statement). Loan: loanBalance sets principal and clears accrued interest and the as-of date, or payoffBalance backs principal out of the payoff (optional asOf, default today). Send one of those loan fields, not both. Agents syncing a loan from a bank feed send payoffBalance, never loanBalance, because the provider balance includes accrued interest. The back-out uses the daily formula for every interest method. APR 0 sets principal equal to the payoff. A plan-context payoffBalance is 400.",
                "none",
                "At least one of balance: decimal?, currentBalance: decimal?, statementBalance: decimal?, loanBalance: decimal?, payoffBalance: decimal? >= 0. asOf: date? year 1970-2200, used with payoffBalance. Do not send statementBalance from a bank sync. Do not send both loanBalance and payoffBalance.",
                "200 account, 404, or 400."),
            R("GET", "/accounts/{id}/amortization",
                "Legacy loan amortization list from the shared calculator. Not plan-overlay aware. maxPayments still truncates this route. 400 if the account is not a loan. Prefer GET /loans/{id}/schedule for the full remaining term.",
                "maxPayments: int 1-3600, default 360.",
                "none",
                "200 payment array, 400, or 404."),
            R("GET", "/loans",
                "Loan summaries for this workspace. Full remaining term. Interest this year is an estimate.",
                "includeInactive: bool default false.",
                "none",
                "200 array of loan summaries."),
            R("GET", "/loans/{id}/summary",
                "One loan: principal, accrued interest (and whether it is estimated), as-of date, payoff balance, interest method, nextPayment {date, amount, interest, principal}, finalPayment {date, amount}, effective firstPaymentDate, firstPaymentDateStored, maturityDate, APR, payment, paying account, payoff date, payments left, interest left, total lifetime interest (totalLifetimeInterest and totalLifetimeInterestNote), total left, original amount, start date, percent paid off, interest-this-year estimate, warnings. 404 for a non-loan or another workspace.",
                "none",
                "none",
                "200 loan summary, or 404."),
            R("GET", "/loans/{id}/schedule",
                "payments stays the remaining amortization from the current principal. pastPayments are original-schedule rows on or before as-of (estimates). When the simulated principal differs from the actual principal by more than $0.01, the last past row shows the actual principal and balanceAdjustment. history includes originalScheduleExpectedPrincipal, actualPrincipal, difference, adjustmentApplied, and note. A maturity date stops the schedule and makes that date's payment the final one. lifetimeInterestPaidEstimate sums interest on the past rows and is an estimate, not posted payments. totalLifetimeInterest adds that estimate to interest left (remaining totalInterest) when the loan pays off. It is exact when no payment has come due, including a brand-new loan. When past rows exist, the past portion is estimated from the original terms. totalLifetimeInterest is null when the loan does not pay off. It is also null when original amount or start date is missing and a payment may already have come due, because past interest is unknown and interest left is not reported as the lifetime total. If the first payment is still after as-of, totalLifetimeInterest equals interest left and is exact. totalLifetimeInterestNote says which. includePast=false omits pastPayments and still returns history, the lifetime estimate, and totalLifetimeInterest. Safety cap of 1200 payments is the only truncation.",
                "includePast: bool default true.",
                "none",
                "200 { loanId, asOf, neverPaysOff, hitSafetyCap, payoffDate, paymentCount, totalInterest, payments, pastPayments, history, lifetimeInterestPaidEstimate, lifetimeInterestPaidNote, totalLifetimeInterest, totalLifetimeInterestNote }, or 404."),
            R("GET", "/loans/{id}/what-if",
                "Extra-payment comparison. The lump sum is applied to principal immediately on as-of, before the next payment's interest. Interest saved and months saved are null unless both the baseline and the scenario pay off.",
                "extraMonthly: decimal >= 0 default 0. lumpSum: decimal >= 0 default 0.",
                "none",
                "200 { asOf, extraMonthly, lumpSum, lumpSumConvention, baseline, scenario, interestSaved, paymentsSaved, monthsSaved }. 400 when an amount is negative. 404 when the id is not a loan in this workspace."),
            R("DELETE", "/accounts/{id}",
                "Soft-delete (isActive false) on the real budget. Tombstone inside a plan.",
                "none",
                "none",
                "204, or 404."),

            R("GET", "/categories",
                "Categories. Not plan-scoped. X-Budget-Plan is ignored.",
                "none",
                "none",
                "200 category array."),
            R("GET", "/categories/{id}",
                "One category.",
                "none",
                "none",
                "200 category, or 404."),
            R("POST", "/categories",
                "Create a category on the real budget.",
                "none",
                CategoryBody,
                "201 category and Location."),
            R("PUT", "/categories/{id}",
                "Replace a category.",
                "none",
                CategoryBody,
                "200 category, or 404."),
            R("DELETE", "/categories/{id}",
                "Delete a category that nothing still uses.",
                "none",
                "none",
                "204, 404, or 400 when it is in use."),

            R("GET", "/expenses",
                "Expenses in the active plan overlay, including amountPolicy and matchAlias.",
                "none",
                "none",
                "200 expense array."),
            R("GET", "/expenses/{id}",
                "One expense. amountPolicy and matchAlias are on the real row.",
                "none",
                "none",
                "200 expense, or 404."),
            R("POST", "/expenses",
                "Create an expense. amountPolicy defaults to Unset when omitted.",
                "none",
                ExpenseBody,
                "201 expense and Location. 400 when categoryId or paymentAccountId is missing."),
            R("PUT", "/expenses/{id}",
                "Replace editable fields. Omitting amountPolicy or matchAlias, or sending them null, keeps the stored values.",
                "none",
                ExpenseBody,
                "200 expense, 404, or 400."),
            R("PATCH", "/expenses/{id}",
                "Change only JSON properties that are present. Explicit null clears nullable fields such as matchAlias, endDate, and paymentAccountId. amountPolicy cannot be null. A real-budget amount change is logged as Manual.",
                "none",
                "Any subset of the POST body. See gotchas.",
                "200 expense, 404, or 400."),
            R("GET", "/expenses/{id}/amount-history",
                "Amount changes: AutoUpdate, ProposalAccepted, or Manual.",
                "none",
                "none",
                "200 history, or 404."),
            R("DELETE", "/expenses/{id}",
                "Hard-delete on the real budget. Tombstone inside a plan.",
                "none",
                "none",
                "204, or 404."),

            R("GET", "/incomes", "Incomes in the active plan overlay.", "none", "none", "200 income array."),
            R("GET", "/incomes/{id}", "One income.", "none", "none", "200 income, or 404."),
            R("POST", "/incomes", "Create an income.", "none", IncomeBody, "201 income and Location."),
            R("PUT", "/incomes/{id}", "Replace an income.", "none", IncomeBody, "200 income, 404, or 400."),
            R("DELETE", "/incomes/{id}", "Hard-delete on the real budget. Tombstone inside a plan.", "none", "none", "204, or 404."),

            R("GET", "/transfers", "Transfers in the active plan overlay. A credit-card payment is a transfer. amount is the stored value. A dynamic payment also returns resolvedNextAmount and resolvedNextDate from the projection walk; those are null when the transfer is not dynamic or the next occurrence cannot be resolved.", "none", "none", "200 transfer array."),
            R("GET", "/transfers/{id}", "One transfer. amount stays the stored value. resolvedNextAmount and resolvedNextDate are the next projected dynamic payment, or null.", "none", "none", "200 transfer, or 404."),
            R("POST", "/transfers", "Create a transfer. Dynamic amount types are CurrentBalance or StatementBalance. A regularly used card paid by statement uses useDynamicAmount true. A carried-debt payoff uses a larger fixed amount into the card, capped at remaining debt.", "none", TransferBody, "201 transfer and Location."),
            R("PUT", "/transfers/{id}", "Replace a transfer.", "none", TransferBody, "200 transfer, 404, or 400."),
            R("DELETE", "/transfers/{id}", "Hard-delete on the real budget. Tombstone inside a plan.", "none", "none", "204, or 404."),

            R("GET", "/plans", "What-if plans for this workspace. The real budget is not a plan row.", "none", "none", "200 plan array."),
            R("GET", "/plans/{id}", "One plan.", "none", "none", "200 plan, or 404."),
            R("POST", "/plans", "Create an empty overlay. Nothing is copied.", "none", PlanBody, "201 plan and Location."),
            R("PUT", "/plans/{id}", "Rename a plan.", "none", PlanBody, "200 plan, or 404."),
            R("POST", "/plans/{id}/clone", "Copy one plan's overrides, plan-only rows, and plan-scoped skips onto a new plan.", "none", PlanBody, "201 plan and Location, or 404."),
            R("POST", "/plans/{id}/apply", "Write the overlay onto the real budget, promote plan-only rows, and delete the plan. Destructive.", "none", "none", "204, or 404."),
            R("DELETE", "/plans/{id}", "Delete a plan and its overrides. The real budget stays.", "none", "none", "204, or 404."),

            R("GET", "/projections/summaries",
                "Per-account projection summary read off the same rows as /projections/accounts/{id}: projected balance (the last row), willOverdraft, first and worst row below zero dated by effectiveDate, so never in the past (an account already below zero, or overdrawn by a past-due row, is flagged today), projectedInterestEarned (checking/savings APY credits), and projectedInterestCharged (credit-card APR charges).",
                "daysAhead: int 1-3650, default 365.",
                "none",
                "200 summary map."),
            R("GET", "/projections/accounts",
                "Day-by-day projection rows for every account. Each account starts with an Initial row dated UTC today at the stored balance. Then past-due rows: an expense, income, or transfer side from the previous 7 days that is not skipped and has no applied or proposed bank match, with isPastDue true, date kept at the scheduled day, and effectiveDate today. Interest postings are rows with type Interest: positive on checking/savings, a charge on a credit card.",
                "daysAhead: int 1-3650, default 365.",
                "none",
                "200 rows."),
            R("GET", "/projections/accounts/{id}",
                "Day-by-day projection for one account, starting with an Initial row dated UTC today at the stored balance. Then past-due rows: an expense, income, or transfer side from the previous 7 days that is not skipped and has no applied or proposed bank match, with isPastDue true, date kept at the scheduled day, and effectiveDate today. Interest postings are rows with type Interest (description Interest earned or Interest charge). They cannot be skipped or locked.",
                "daysAhead: int 1-3650, default 365.",
                "none",
                "200 rows, or 404."),
            R("GET", "/projections/accounts/{id}/balance",
                "Projected balance on one date.",
                "date: date required (YYYY-MM-DD).",
                "none",
                "200 { accountId, date, balance }, 400, or 404."),
            R("GET", "/projections/accounts/{id}/overdraft",
                "Whether one cash account goes below zero, or a card goes over its limit, at any point in the window, and the first date. Same values as that account's /projections/summaries entry. A loan is never flagged.",
                "daysAhead: int 1-3650, default 365.",
                "none",
                "200 { accountId, willOverdraft, nextOverdraftDate }, or 404."),
            R("GET", "/projections/cash-flow",
                "Combined cash-flow projection across accounts, starting from the sum of stored balances. Includes the same past-due rows (isPastDue, effectiveDate today) as /projections/accounts/{id}.",
                "daysAhead: int 1-3650, default 365.",
                "none",
                "200 rows."),
            R("GET", "/projections/upcoming-bills",
                "Expense occurrences from today through the horizon. Loan payments are not included.",
                "daysAhead: int 1-3650, default 30.",
                "none",
                "200 rows."),
            R("POST", "/projections/skip",
                "Skip one occurrence (RecurringItemException with no amount). 404 when the item is not in this workspace and active plan.",
                "none",
                OccurrenceBody,
                "204, 404, or 400."),
            R("POST", "/projections/unskip",
                "Remove a skip for that occurrence. Same 404 rule. Does not remove a real-budget skip while a plan is selected.",
                "none",
                OccurrenceBody,
                "204, 404, or 400."),
            R("POST", "/projections/lock",
                "Lock one occurrence without changing the recurring item. Expense or Income: the actual amount and/or the actual payment day (dateOverride); the row stays in the projection with isLocked true, and originalDate is the scheduled day when it moved. Transfer or Loan: one side (or a loan payment) at an amount; accountId and amount are required. A lock and a skip replace each other on the same occurrence. 404 is checked before the lock fields.",
                "none",
                OccurrenceBody,
                "204, 404, or 400."),
            R("POST", "/projections/unlock",
                "Remove a lock: the occurrence returns to its scheduled amount and day. occurrenceDate is the scheduled day (originalDate on a moved row). accountId is required for Transfer and Loan, optional for Expense and Income. 404 is checked first.",
                "none",
                OccurrenceBody,
                "204, 404, or 400."),

            R("GET", "/forecast/overdrafts",
                "Accounts-page overdraft and over-limit forecast. Loans are listed with tracked=false and are never flagged. asOf is UTC today. Alert the user when atRiskCount is not zero.",
                "daysAhead: int 1-3650, default 180. atRiskOnly: bool default false.",
                "none",
                "200 { asOf, daysAhead, atRiskCount, accounts[] }. Each account has accountId, name, type, currentBalance, creditLimit, availableCredit, willOverdraft, firstOverdraftDate, firstOverdraftAmount, worstOverdraftDate, worstOverdraftAmount, projectedBalance, tracked, riskKind (Overdraft|OverLimit|null)."),
            R("GET", "/analysis",
                "Monthly-normalized budget breakdown for the active plan or the real budget. Includes active loan payments (itemType Loan, in the Loan Repayment, Loan, Loans, or Debt category, else a synthetic Fixed Loan Repayment category) and omits expenses, incomes, and transfers whose endDate has passed. A transfer into an included loan is left out so the payment counts once. A dynamic card payment uses the next projected occurrence for monthlyAmount when the walk can resolve it, and never treats the stored amount of 0 as the bill. Exempt categories stay out of allocated totals.",
                "none",
                "none",
                "200 analysis. Each item may include useDynamicAmount, dynamicAmountLabel, resolvedNextAmount, and resolvedNextDate."),

            R("POST", "/bank-transactions/ingest",
                "Idempotent upsert by (workspace, providerTxnId). Pending rows are stored and never matched. Max 1000.",
                "removePendingOlderThanDays: int 0-3650, default 10. Deletes stale unmatched pending rows in this workspace.",
                IngestBody,
                "200 ingest result. 400 when accountId is not a real-budget account in this workspace, or the batch is too large."),
            R("GET", "/bank-transactions/categories",
                "Category audit of posted bank spending. Every Plaid category in the window is listed, including Uncategorized. Repeated merchant or transaction names collapse into one row with count, total spend, average, firstSeen, lastSeen, and a sample raw name. isCovered and coveredByExpenseIds/Names list an expense only when its name, description, or alias matches the category, or when it covers a meaningful share of that category's charges through an alias, a full name match, or an Estimate category match. A similar dollar amount alone does not attribute the category. Defaults to the last 90 days through today (UTC). days=30 is a recent check; days=180 or days=365 is a seasonal or annual check. Real budget only.",
                "days: int 1-730, default 90. startDate/endDate: date? (yyyy-MM-dd). from/to remain aliases. When no window is sent, UTC today-90 through today. If only startDate, endDate defaults to today. If only endDate, startDate defaults to endDate minus (days ?? 90). days cannot be combined with both startDate and endDate. startDate cannot be after endDate. Window max 730 days. accountId: int? (404 outside this workspace). includeExcluded: bool default false (pending, income, refunds, credits, internal transfers, and credit-card payments stay out).",
                "none",
                "200 { windowStart, windowEnd, windowDays, earliestTransactionDate, effectiveDays, categoryCount, totalSpend, totalTransactionCount, uniqueMerchantCount, categories[] }. monthlyEquivalent scales to effectiveDays. Each category has category, categoryPrimary, categoryDetailed, totalSpend, monthlyEquivalent, transactionCount, uniqueMerchantCount, isCovered, coveredByExpenseIds, coveredByExpenseNames, merchants[]. 400 on a plan header or a bad window. 404 when accountId is missing."),
            R("GET", "/bank-transactions",
                "Newest posted date first. Each row includes its Applied or Proposed match when it has one. category, merchant, and offset are optional drill-down filters; omitting them keeps the previous list behavior.",
                "from: date?. to: date?. accountId: int?. pending: bool?. matched: bool?. category: string? (case-insensitive match on the humanized label, CategoryDetailed, or CategoryPrimary). merchant: string? (case-insensitive substring of MerchantName or Name). limit: int default 200, max 1000. offset: int default 0, >= 0.",
                "none",
                "200 transaction array. 400 when limit, offset, or the date window is invalid."),
            R("POST", "/bank-transactions/match",
                "Match posted debits to real-budget expense occurrences. dryRun writes nothing. X-Budget-Plan other than real is 400.",
                "dryRun: bool default false. from: date default UTC today-10. to: date default UTC today. Range max 120 days.",
                "none",
                "200 match run: matches, amountUpdates, amountProposals, unmatchedOccurrences. 400 on a plan header or a range over 120 days."),

            R("GET", "/matches",
                "Matches in this workspace.",
                "status: Applied|Proposed|Rejected|Undone. from: date?. to: date? (occurrence dates).",
                "none",
                "200 match array."),
            R("GET", "/matches/{id}",
                "One match. 404 outside this workspace.",
                "none",
                "none",
                "200 match, or 404."),
            R("POST", "/matches",
                "Manually link a posted transaction to an expense occurrence. Kind Manual. Applied. Pending cannot be linked. A rejected triple may be linked.",
                "none",
                "bankTransactionId: int required. expenseId: int required. occurrenceDate: date required.",
                "201 match and Location. 400 on a plan header or a pending transaction."),
            R("POST", "/matches/{id}/confirm",
                "Proposed becomes Applied and the occurrence is skipped. A match with no name signal stores a descriptor on matchAlias. updateAmount true is allowed only when note is \"amount differs\".",
                "none. X-Budget-Plan other than real is 400.",
                "Optional { updateAmount: bool }. Empty body means updateAmount false.",
                "200 match, 404, or 400."),
            R("POST", "/matches/{id}/reject",
                "Proposed becomes Rejected and that triple is not proposed again.",
                "none. X-Budget-Plan other than real is 400.",
                "none",
                "200 match, 404, or 400."),
            R("POST", "/matches/{id}/undo",
                "Applied becomes Undone. Unskip runs only when this match created the skip.",
                "none. X-Budget-Plan other than real is 400.",
                "none",
                "200 match, 404, or 400."),

            R("GET", "/spend-review",
                "Spend review over posted bank transactions. missingRecurring finds uncovered subscriptions and bills and returns a POST /expenses body. unbudgetedCategories flags bank categories whose monthly-equivalent spend meets unbudgetedCategoryMinMonthly and returns an Estimate expense body. budgetDrift compares active expenses to actual spend and returns a PATCH /expenses/{id} body whose amount stays in that expense's frequency. incomeReview reports missing recurring deposits, income drift, and stale budgeted income. transferReview reports missing recurring transfers, transfer drift, and stale budgeted transfers, with paired legs collapsed. If transferReview or repeated payments point at a credit card that is not tracked yet, prompt the user to add it. Expense findings exclude income, refunds, credits, internal transfers, and credit-card payments. Active dismissals and unexpired snoozes are hidden unless includeDismissed=true. Expired snoozes resurface. Real budget only.",
                "days: int 1-730, default 90. lookbackDays remains an alias of days. startDate/endDate: date? (yyyy-MM-dd). If only startDate, endDate defaults to today. If only endDate, startDate defaults to endDate minus (days ?? 90). days cannot be combined with both dates. unbudgetedCategoryMinMonthly: decimal default 100. driftMinPercent: decimal default 15. driftMinMonthlyAmount: decimal default 15. includeDismissed: bool default false.",
                "none",
                "200 { windowStart, windowEnd, lookbackDays, windowDays, earliestTransactionDate, effectiveDays, findingCount, incomeReviewCount, transferReviewCount, suppressedDismissalCount, missingRecurring[], unbudgetedCategories[], budgetDrift[], incomeReview, transferReview }. Monthly averages and the unbudgeted-category floor scale to effectiveDays. 400 on a plan header or an out-of-range query."),
            R("POST", "/spend-review/dismissals",
                "Create or upsert a dismissal for this workspace. Permanent when snoozeUntil is omitted or null. A future snoozeUntil hides the finding until that instant. kind may be Merchant, Category, Drift, Income, IncomeDrift, IncomeStale, Transfer, TransferDrift, or TransferStale.",
                "none",
                DismissalBody,
                "201 dismissal and Location. 400 on validation or a plan header."),
            R("GET", "/spend-review/dismissals",
                "This workspace's dismissals, newest first. Expired snoozes stay hidden unless includeExpired=true.",
                "includeExpired: bool default false.",
                "none",
                "200 dismissal array."),
            R("DELETE", "/spend-review/dismissals/{id}",
                "Remove a dismissal so the finding can appear again. 404 outside this workspace.",
                "none",
                "none",
                "204, or 404."),

            R("POST", "/feedback",
                "Always file a feedback message here whenever something goes wrong or you find a bug, and also for feature requests and complaints. Use type Bug and source Agent for errors and bugs you found. Anonymous calls are rejected. Status starts at New and cannot be changed here.",
                "none",
                "type: string required (FeatureRequest|Bug|Complaint|Other). source: string required (Agent|User; Agent when the agent raised it, User when the user did). title: string required max 150. description: string required max 4000. severity: string? (Low|Medium|High|Critical). context: string? max 1000 (endpoint or request id). agentName: string? max 100. Strings are trimmed. A title or description that contains an API key (bgt_ plus 20 or more url-safe characters) is rejected and not stored.",
                "201 feedback item and Location. 400 validation (bad enum, missing or too-long field, or a secret in title or description). 409 when this workspace already submitted the same type, title, and description within 24 hours (the existing id is in the problem detail; the row is not duplicated). 429 when this workspace has 20 submissions in the rolling hour or 200 in the rolling 24 hours. The response never includes submittedByUserId, apiKeyId, or adminNote."),
            R("GET", "/feedback",
                "This workspace's feedback, newest first, including status. There is no way to change status on the API.",
                "status: New|Triaged|Planned|Done|WontFix, optional. Unknown is 400. limit: int 1-200, default 200. offset: int >= 0, default 0.",
                "none",
                "200 array of { id, workspaceId, type, source, title, description, severity, context, agentName, status, createdUtc, updatedUtc }. No submittedByUserId, apiKeyId, or adminNote. 400 on a bad status, limit, or offset."),
            R("GET", "/feedback/{id}",
                "One feedback item in this workspace. Another workspace's id is 404.",
                "none",
                "none",
                "200 the same shape as one list item, or 404. No submittedByUserId, apiKeyId, or adminNote. PUT, PATCH, and DELETE are not registered.")
        ];
    }
}

public sealed record OnboardingRoute(
    string Method,
    string Path,
    string Summary,
    string Auth,
    string Query,
    string Body,
    string Responses);
