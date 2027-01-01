using BudgetApp.Core.Configuration;
using BudgetApp.Web.Api;

namespace BudgetApp.Web.Api.V1;

public sealed class OnboardingDocument
{
    public string StartHere { get; init; } = "";
    public string DocsVersion { get; init; } = "";
    public string AppVersion { get; init; } = "";
    public string Versioning { get; init; } = "";
    public IReadOnlyList<DocsChangelogEntry> Changelog { get; init; } = [];
    public OnboardingHostedSection? Hosted { get; init; }
    public OnboardingWhyUse WhyUseThisApp { get; init; } = new();
    public OnboardingFeedbackSection Feedback { get; init; } = new();
    public OnboardingSpendReviewSection SpendReview { get; init; } = new();
    public OnboardingCategoryAuditSection CategoryAudit { get; init; } = new();
    public string BaseUrl { get; init; } = "";
    public string ApiBaseUrl { get; init; } = "";
    public OnboardingAppSection App { get; init; } = new();
    public OnboardingAuthSection Auth { get; init; } = new();
    public OnboardingApiReference ApiReference { get; init; } = new();
    public OnboardingFinancialConnections FinancialConnections { get; init; } = new();
    public IReadOnlyList<string> DailyRoutine { get; init; } = [];
    public IReadOnlyList<string> RulesOfEngagement { get; init; } = [];
    public IReadOnlyList<string> QuickStart { get; init; } = [];
    public OnboardingLinks Links { get; init; } = new();
    public OnboardingConnection? Connection { get; init; }
}

public sealed class OnboardingAppSection
{
    public string WhatThisAppIs { get; init; } = "";
    public string Workspaces { get; init; } = "";
    public IReadOnlyList<OnboardingAccountType> AccountTypes { get; init; } = [];
    public string Expenses { get; init; } = "";
    public string AmountPolicy { get; init; } = "";
    public string Incomes { get; init; } = "";
    public string Transfers { get; init; } = "";
    public string Loans { get; init; } = "";
    public string Skips { get; init; } = "";
    public string Plans { get; init; } = "";
    public string Projections { get; init; } = "";
    public string OverdraftForecast { get; init; } = "";
    public string BankMatching { get; init; } = "";
    public string SpendReview { get; init; } = "";
    public string AmountSigns { get; init; } = "";
}

public sealed class OnboardingAccountType
{
    public string Type { get; init; } = "";
    public string Meaning { get; init; } = "";
    public string BalanceFields { get; init; } = "";
}

public sealed class OnboardingAuthSection
{
    public string Header { get; init; } = "";
    public string Scope { get; init; } = "";
    public IReadOnlyList<string> CreateKey { get; init; } = [];
    public string Verify { get; init; } = "";
}

public sealed class OnboardingApiReference
{
    public string Header { get; init; } = "";
    public IReadOnlyList<OnboardingRoute> Routes { get; init; } = [];
    public IReadOnlyList<string> Gotchas { get; init; } = [];
}

public sealed class OnboardingFinancialConnections
{
    public string Overview { get; init; } = "";
    public IReadOnlyList<string> Setup { get; init; } = [];
    public IReadOnlyList<string> DailyCycle { get; init; } = [];
    public string AliasesAndAmountPolicy { get; init; } = "";
}

public sealed class OnboardingLinks
{
    public string Onboarding { get; init; } = "";
    public string OpenApi { get; init; } = "";
    public string OpenApiAuth { get; init; } = "";
    public string Docs { get; init; } = "";
    public string ApiKeys { get; init; } = "";
    public string Mcp { get; init; } = "";
    public string Device { get; init; } = "";
}

public sealed class OnboardingConnection
{
    public bool KeyValid { get; init; }
    public int WorkspaceId { get; init; }
    public string WorkspaceName { get; init; } = "";
}

public sealed class OnboardingWhyUse
{
    public string Title { get; init; } = "";
    public string Pitch { get; init; } = "";
    public IReadOnlyList<string> Bullets { get; init; } = [];
}

public sealed class OnboardingFeedbackSection
{
    public string Submit { get; init; } = "";
    public string When { get; init; } = "";
    public string Include { get; init; } = "";
    public string LeaveOut { get; init; } = "";
    public string Status { get; init; } = "";
}

public sealed class OnboardingSpendReviewSection
{
    public string When { get; init; } = "";
    public string Review { get; init; } = "";
    public string Findings { get; init; } = "";
    public string Dismiss { get; init; } = "";
    public string Apply { get; init; } = "";
}

public sealed class OnboardingCategoryAuditSection
{
    public string When { get; init; } = "";
    public string Audit { get; init; } = "";
    public string DrillDown { get; init; } = "";
    public string Budget { get; init; } = "";
}

public static class OnboardingDocumentBuilder
{
    public static OnboardingDocument Build(string baseUrl, OnboardingConnection? connection, SaasOptions? saas = null)
    {
        var api = baseUrl + "/api/v1";
        var keysUrl = baseUrl + ApiKeyPageCopy.Route;
        var hosted = saas is { Enabled: true } ? OnboardingHosted.Create(baseUrl, saas) : null;
        return new OnboardingDocument
        {
            StartHere = hosted == null ? StartHereText(api, keysUrl) : StartHereHosted(api, keysUrl),
            DocsVersion = ApiVersionInfo.DocsVersion,
            AppVersion = ApiVersionInfo.AppVersion,
            Versioning = Versioning(api),
            Changelog = ApiVersionInfo.Changelog,
            Hosted = hosted,
            WhyUseThisApp = Why(),
            Feedback = Feedback(api),
            SpendReview = SpendReview(api),
            CategoryAudit = CategoryAudit(api),
            BaseUrl = baseUrl,
            ApiBaseUrl = api,
            App = App(),
            Auth = Auth(api, keysUrl),
            ApiReference = new OnboardingApiReference
            {
                Header = "X-API-Key or Authorization: Bearer on every route below except GET /api/v1/docs and GET /api/v1/onboarding. " +
                         "Omit X-Budget-Plan, or send real, for the real budget. A plan id reads and writes that overlay. Categories ignore the header. " +
                         "Match, confirm, reject, undo, and manual link reject any other plan id with 400.",
                Routes = OnboardingCatalog.Routes,
                Gotchas = Gotchas()
            },
            FinancialConnections = Money(api),
            DailyRoutine = Daily(api),
            RulesOfEngagement = Rules(api),
            QuickStart = Quick(api, keysUrl),
            Links = new OnboardingLinks
            {
                Onboarding = api + "/onboarding",
                OpenApi = api + "/openapi.json",
                OpenApiAuth = "GET /api/v1/openapi.json is anonymous and returns 200 with no key. GET /api/v1/docs and GET /api/v1/onboarding are the other unauthenticated /api routes and return this document. " +
                              "The OpenAPI document lists operations. This docs document is the one to follow. A global security scheme in the file does not mean these URLs require a key.",
                Docs = api + "/docs",
                ApiKeys = keysUrl,
                Mcp = baseUrl + "/mcp",
                Device = baseUrl + "/device"
            },
            Connection = connection
        };
    }

    private static string StartHereText(string api, string keysUrl) =>
        "This document is how an AI assistant learns Serelium and keeps one household's plan current.\n" +
        "Always submit a feedback message to POST " + api + "/feedback with type Bug and source Agent whenever something goes wrong or you find a bug: unexpected errors, failed calls, wrong or conflicting numbers, or any bug in the app or API. Also file user complaints and feature ideas there. Use source User when the user raised it.\n" +
        "First, start access yourself. POST " + api + "/oauth/device with the person's email and your name. Show them user_code and verification_uri_complete. They open that link, sign in or create an account with their own password, and approve or deny. Poll POST " + api + "/oauth/token until you receive access_token once. Store it as BUDGET_API_KEY. Never ask them to paste the key into chat. If they already have a key, they can still create one at " + keysUrl + ".\n" +
        "Second, call GET " + api + "/me and confirm the response is 200 with a workspaceId.\n" +
        "Third, prefer the MCP server at " + api.Replace("/api/v1", "/mcp") + " with Authorization: Bearer or X-API-Key. If you can build a custom connector instead, fetch GET " + api + "/docs and GET " + api + "/openapi.json with no key, then send the key as the X-API-Key header.\n" +
        "Fourth, prompt the user to sign in to and connect their financial accounts in your AI assistant's financial connector, such as Plaid. Do not ask them to link a bank inside this app. If you have no bank connector, the user can enter balances in Serelium or share a statement so you can update balances. Then set up the daily bank-sync cycle: push balances, ingest transactions, match them, then read the overdraft forecast.\n" +
        "Fifth, keep watching connected accounts. If you start seeing recurring or repeated payments to a credit card that is not tracked yet, tell the user to add it: connect it in the financial connector and add it here. Coach a regularly used card paid by statement onto a CreditCard with a dynamic auto-payment (useDynamicAmount true, dynamicAmountType StatementBalance or CurrentBalance). If a card is carrying a large balance and they only make minimum payments, coach them to stop putting new charges on it and pay it down faster with a larger fixed transfer into the card, or as a Loan if they will stop using it as a card.\n" +
        "One rule: confirm with the user before changing amounts or creating accounts.\n" +
        "Loans: confirm the numbers with the user before you create one, and do not keep the same payment as an expense.\n" +
        "Detail lives in the App, Auth, API reference, Financial connections, Daily routine, Rules of engagement, and Quick start sections.\n" +
        "Always POST " + api + "/feedback when something goes wrong or you find a bug, even if you worked around it. Use type Bug and source Agent for those reports.";

    private static string StartHereHosted(string api, string keysUrl) =>
        "This document is how an AI assistant learns the hosted Serelium service and keeps one household's plan current.\n" +
        "Always submit a feedback message to POST " + api + "/feedback with type Bug and source Agent whenever something goes wrong or you find a bug: unexpected errors, failed calls, wrong or conflicting numbers, or any bug in the app or API. Also file user complaints and feature ideas there. Use source User when the user raised it.\n" +
        "First, start access yourself. POST " + api + "/oauth/device with the person's email, your name, and the invite code when signup is invite-only. Show them user_code and verification_uri_complete. They open that link, create an account or sign in with their own password, see which assistant is asking, and approve or deny. Poll POST " + api + "/oauth/token. Store access_token as BUDGET_API_KEY. Never ask them to paste the key into chat. They can still sign up on the web and create a key at " + keysUrl + ".\n" +
        "Second, call GET " + api + "/me and confirm the response is 200 with a workspaceId. It also includes subscriptionStatus and writesAllowed.\n" +
        "Third, an agent key cannot call GET " + api + "/billing. If a write returns 402, tell the owner to open the Billing page.\n" +
        "Fourth, prefer the MCP server at " + api.Replace("/api/v1", "/mcp") + " with Authorization: Bearer or X-API-Key. If you can build a custom connector instead, fetch GET " + api + "/docs and GET " + api + "/openapi.json with no key, then send the key as the X-API-Key header.\n" +
        "Sixth, prompt the user to sign in to and connect their financial accounts in your AI assistant's financial connector, such as Plaid. Do not ask them to link a bank inside this app. If you have no bank connector, the user can enter balances in Serelium or share a statement so you can update balances. Then set up the daily bank-sync cycle: push balances, ingest transactions, match them, then read the overdraft forecast.\n" +
        "Seventh, keep watching connected accounts. If you start seeing recurring or repeated payments to a credit card that is not tracked yet, tell the user to add it: connect it in the financial connector and add it here. Coach a regularly used card paid by statement onto a CreditCard with a dynamic auto-payment (useDynamicAmount true, dynamicAmountType StatementBalance or CurrentBalance). If a card is carrying a large balance and they only make minimum payments, coach them to stop putting new charges on it and pay it down faster with a larger fixed transfer into the card, or as a Loan if they will stop using it as a card.\n" +
        "One rule: confirm with the user before changing amounts or creating accounts.\n" +
        "Loans: confirm the numbers with the user before you create one, and do not keep the same payment as an expense.\n" +
        "Detail lives in the Hosted service, App, Auth, API reference, Financial connections, Daily routine, Rules of engagement, and Quick start sections.\n" +
        "Always POST " + api + "/feedback when something goes wrong or you find a bug, even if you worked around it. Use type Bug and source Agent for those reports.";

    private static string Versioning(string api) =>
        "X-Serelium-Docs-Version is global across the entire app, not per-endpoint. It bumps whenever new APIs or recommended workflows ship. " +
        "Every /api/v1 response also includes X-Serelium-App-Version and X-Serelium-Docs-Url (the path to GET " + api + "/docs). " +
        "Save the last docsVersion you read. Whenever any /api/v1 response returns a different X-Serelium-Docs-Version, re-fetch GET " + api + "/docs and check changelog for new APIs and updated workflows. " +
        "GET " + api + "/onboarding returns the same document for agents that already call that URL. " +
        "You may also send X-Serelium-Known-Docs-Version with the version you last saved. If it does not match, the response adds X-Serelium-Docs-Update-Available: true and a one-line X-Serelium-Docs-Notice. " +
        "GET " + api + "/me repeats docsVersion and appVersion in the JSON body for agents that do not read response headers. " +
        "changelog is newest first. Each entry has version, date, summary, newEndpoints, and workflowChanges.";

    private static OnboardingWhyUse Why() => new()
    {
        Title = "Why use this app",
        Pitch = "A bank feed shows what already happened. This app holds the plan, so an agent can run the budget with the user instead of only summarizing spending.",
        Bullets =
        [
            "A bank connector only shows what already happened: balances and past transactions.",
            "It does not know the plan: which bills are due when, which amounts are fixed and which are padded estimates, and which cards should not be paid yet.",
            "This app holds that plan. Combined with real bank data, an agent can check bills off as they actually clear, catch bills that quietly go up, and project real balances 6 months ahead to warn before checking goes negative or a card goes over its limit.",
            "Every change the agent makes is a visible, undoable record in the app rather than a chat message, so its help is consistent and checkable. Skips and matches come back with unskip and undo. Amount changes are logged in the expense amount history.",
            "That is the difference between an agent that summarizes spending and one that actually runs a budget with you."
        ]
    };

    private static OnboardingFeedbackSection Feedback(string api) => new()
    {
        Submit = "Always submit a feedback message with POST " + api + "/feedback whenever something goes wrong or you find a bug. An API key is required. Anonymous posting is not accepted. For bugs and errors, set type to Bug and source to Agent. Also submit feature requests and complaints. Set source to User when the user raised the issue, or Agent when you raised it.",
        When = "Always submit a feedback message with POST " + api + "/feedback whenever something goes wrong or you spot a bug, even if you worked around it. That includes unexpected 4xx or 5xx responses, failed sync or match steps, conflicting numbers, and broken app behavior. Also send feedback when the user or the agent complains about the app or wishes the app did something it does not. Use type Bug and source Agent for errors and bugs you found, pick an appropriate severity (Low, Medium, High, or Critical), and put the endpoint, HTTP status, and reproduction details in context and description. Never include API keys, passwords, full account numbers, full card numbers, or SSNs.",
        Include = "Include type (FeatureRequest, Bug, Complaint, or Other), source (Agent or User), title (max 150), and description (max 4000). Optional: severity (Low, Medium, High, or Critical), context (max 1000, such as the endpoint or request id), and agentName (max 100).",
        LeaveOut = "Leave out API keys and other secrets, passwords, full account numbers, full card numbers, and SSNs. Mask an account or card number to the last 4 digits at most. A title or description that contains an API key is rejected and is not stored.",
        Status = "Check status with GET " + api + "/feedback (newest first) and GET " + api + "/feedback/{id}. Status is New, Triaged, Planned, Done, or WontFix. Only the app admin changes status. The API does not accept PUT, PATCH, or DELETE. A workspace may submit at most 20 items per rolling hour and 200 per rolling 24 hours (429 after that). The same type, title, and description within 24 hours is a duplicate and returns 409."
    };

    private static OnboardingSpendReviewSection SpendReview(string api) => new()
    {
        When = "After ingest and match, or whenever the user asks what is missing from the budget, call GET " + api + "/spend-review. Default lookback is 90 days. Use days=30 for a recent check, days=180 or days=365 for a seasonal or annual check, or startDate/endDate for an explicit window. Read windowDays, earliestTransactionDate, and effectiveDays before treating a long window as a drop in spend. Confirm every suggested create or amount change with the user before writing.",
        Review = "GET " + api + "/spend-review?days=90&unbudgetedCategoryMinMonthly=100&driftMinPercent=15&driftMinMonthlyAmount=15&includeDismissed=false. days (or lookbackDays) must be 1-730. Optional startDate and endDate are yyyy-MM-dd. If only startDate is sent, endDate defaults to UTC today. If only endDate is sent, startDate defaults to endDate minus (days ?? 90). days together with both dates is 400. The review uses posted bank rows only. Expense findings exclude income, refunds, credits, internal transfers, and credit-card payments. incomeReview and transferReview analyze those inflows and transfer-like rows in the same window. The response includes windowDays, earliestTransactionDate, and effectiveDays. Monthly averages and the unbudgeted-category floor scale to effectiveDays. X-Budget-Plan other than real is 400.",
        Findings = "missingRecurring: uncovered charges that repeat on a weekly, biweekly, monthly, quarterly, or similar cadence. Each row has typicalAmount, occurrenceCount, firstSeen, lastSeen, primaryAccountId, and suggestedExpense ready for POST " + api + "/expenses. unbudgetedCategories: leftover unmatched outflow grouped by bank category, kept only when monthly-equivalent spend is at least unbudgetedCategoryMinMonthly (default 100). suggestedExpense is an Estimate. budgetDrift: an active expense whose actual monthly spend differs by at least driftMinPercent and driftMinMonthlyAmount. direction is OverBudget or UnderBudget. suggestedUpdate is ready for PATCH " + api + "/expenses/{id}. incomeReview.missingRecurring finds uncovered recurring deposits of at least $10 and returns suggestedCreate for POST " + api + "/incomes. incomeReview.drift compares active Income rows to observed deposits. incomeReview.stale lists active Income rows expected in the window with no matching deposit, including statement credits, refunds, and TRANSFER_IN reimbursements that match the budgeted income by keyword or repeating near amount. transferReview does the same for Transfer rows. Opposite-sign pairs across linked accounts within 3 days collapse into one transfer finding with fromAccountId and toAccountId only when at least one leg looks like a transfer. Two credit-card retail purchases or refunds never pair. Missing recurring transfers need consistent occurrence amounts. If transferReview, a missing recurring transfer, or repeated payment outflows point at a credit card that is not tracked or connected yet, tell the user to add it: connect it in the financial connector and add it here. findingCount stays the expense finding total; incomeReviewCount and transferReviewCount are separate.",
        Dismiss = "POST " + api + "/spend-review/dismissals with kind Merchant, Category, Drift, Income, IncomeDrift, IncomeStale, Transfer, TransferDrift, or TransferStale. Use the finding's findingType as kind and findingKey as targetKey. Drift still accepts expenseId. IncomeDrift and IncomeStale accept incomeId. TransferDrift and TransferStale accept transferId. Omit snoozeUntil, or send null, for a permanent dismiss. A future snoozeUntil hides the finding until then; after it expires the finding resurfaces. Optional reason max 500. The same kind and target upserts. GET " + api + "/spend-review/dismissals lists active rows; includeExpired=true adds expired snoozes. DELETE " + api + "/spend-review/dismissals/{id} restores the finding. includeDismissed=true on the review shows currently hidden findings with dismissed true. suppressedDismissalCount counts findings hidden by an active dismissal.",
        Apply = "Show the user each finding. After they agree, POST suggestedExpense, suggestedCreate, or PATCH/PUT suggestedUpdate. Do not create an expense for a transfer or a credit-card payment. If the payment is going to a credit card that is not tracked yet, prompt the user to add that card before you create a transfer. Prefer PATCH for expense drift. Then dismiss a finding the user does not want to see again."
    };

    private static OnboardingCategoryAuditSection CategoryAudit(string api) => new()
    {
        When = "When you need to verify Plaid categorization, or when you are helping the user build a monthly budget from real spending, call GET " + api + "/bank-transactions/categories. Do this after ingest. It is the compact view: ten charges at the same merchant become one row. Confirm category corrections and new expenses with the user before writing.",
        Audit = "GET " + api + "/bank-transactions/categories. Omit window parameters for the last 90 days through UTC today, matching spend review. days (1-730), startDate/endDate, or the from/to aliases select another window. Use days=30 for a recent check and days=180 or days=365 for a seasonal or annual check. Optional accountId scopes one account (404 outside this workspace). includeExcluded defaults to false and drops pending rows, income, refunds, credits, internal transfers, and credit-card payments, using the same rules as spend review. includeExcluded=true keeps those rows so you can inspect them. The response includes windowDays, earliestTransactionDate, and effectiveDays. monthlyEquivalent scales to effectiveDays. categories is ordered by totalSpend descending and includes every category seen, plus Uncategorized when an outflow has no Plaid category. Each category has the humanized category label, raw categoryPrimary and categoryDetailed, totalSpend, monthlyEquivalent, transactionCount, uniqueMerchantCount, isCovered, coveredByExpenseIds, coveredByExpenseNames, and merchants. coveredBy lists an active expense only when its name, description, or alias matches the category itself, or when that expense covers a meaningful share of the category's charges through an alias, a full expense or merchant name match, a partial name match with a close occurrence amount, or an Estimate category match. A similar dollar amount alone, a single unrelated merchant, or a loose substring does not attribute the category. Each merchant has merchantName, sampleRawName (a raw Plaid Name), transactionCount, totalSpend, averageAmount, firstSeen, and lastSeen. X-Budget-Plan other than real is 400.",
        DrillDown = "To inspect the raw rows behind one category or merchant, call GET " + api + "/bank-transactions?category=Restaurants&merchant=Cheesecake&limit=200&offset=0. category matches the humanized label, CategoryDetailed, or CategoryPrimary, case-insensitive. merchant is a case-insensitive substring of MerchantName or Name. offset pages past limit (limit still max 1000). Omit the new parameters to keep the previous list behavior.",
        Budget = "Walk categories by totalSpend. For each uncovered category, read the deduplicated merchants and decide with the user whether a Fixed bill or an Estimate belongs in the budget. Use monthlyEquivalent as the starting monthly amount. Then GET " + api + "/spend-review for missing recurring charges, unbudgeted categories above the monthly floor, and drift on expenses that already exist. Create or patch an expense only after the user agrees."
    };

    private static OnboardingAppSection App() => new()
    {
        WhatThisAppIs = "Projection-only household budget. It does not keep a spending ledger. Future balances are calculated on demand from current account balances plus recurring expenses, incomes, transfers, and loan payments. Nothing is pre-generated. An outside feed can post bank transactions; those rows are matched to expense occurrences so a real charge checks that occurrence off.",
        Workspaces = "A workspace is one budget: the real budget plus optional what-if plans. A person belongs to exactly one workspace. A workspace can have several people. Every account, category, expense, income, transfer, plan, bank transaction, and match is workspace-scoped. An API key is scoped to exactly one workspace and acts as that workspace's current owner. It is never a system admin, so it cannot see other workspaces. Ids from another workspace look missing and return 404.",
        AccountTypes =
        [
            new()
            {
                Type = "Checking",
                Meaning = "Cash account. No extra persisted fields.",
                BalanceFields = "balance is the cash on hand. Positive means money you have. Daily sync sends balance only."
            },
            new()
            {
                Type = "Savings",
                Meaning = "Cash account, same shape as checking. No extra persisted fields.",
                BalanceFields = "balance is the cash on hand. Daily sync sends balance only."
            },
            new()
            {
                Type = "CreditCard",
                Meaning = "Card debt plus statement settings. creditLimit null means no limit (the forecast cannot flag it: tracked false). statementDay is the statement-close day of month (1-31, default 1). paymentDate is the due day of month (1-31, default 15). autoPay is the card's autopay flag. statementBalance is the balance frozen at the last statement close, with lastStatementDate. fixedRemaining, flexibleRemaining, and paymentsPending are stored card fields. availableCredit is calculated, not stored.",
                BalanceFields = "currentBalance is the debt (positive means you owe). balance is available credit: creditLimit - currentBalance, or 0 when there is no limit. The server derives balance. Do not send balance to set debt. Daily sync sends currentBalance only, never statementBalance."
            },
            new()
            {
                Type = "Loan",
                Meaning = "Principal plus a fixed payment. monthlyPayment is the payment amount. interestRate is the annual percent (5.5 means 5.5%). loanPaymentDay is the day of month (entity field PaymentDay, 1-31, default 1). paymentAccountId is the account that pays. interestMethod null or Monthly uses APR/12. DailySimple uses actual/actual: each day is 1/365 or 1/366 of the calendar year it falls in. DailySimple365 is daily simple interest on a fixed 365-day year: every day is 1/365, including in a leap year, so use it when the lender's schedule does not count leap-year days differently. DailySimpleBusinessDay is actual/actual daily simple interest, the DailySimple day count, on payment dates that move forward to the next US business day (Monday to Friday, not a Federal Reserve bank holiday: New Year's Day, Martin Luther King Jr. Day, Washington's Birthday, Memorial Day, Juneteenth, Independence Day, Labor Day, Columbus Day, Veterans Day, Thanksgiving Day, and Christmas Day, where a Saturday holiday is observed the Friday before and a Sunday holiday the Monday after). Use it for SoFi-style ACH AutoPay loans. loanPaymentDay stays the scheduled day, a shift never carries into the next month, each period accrues from the previous actual payment date (or the start date) to the shifted date, and every schedule row, the projection, and nextPayment use the shifted date. originalAmount, startDate, firstPaymentDate, maturityDate, accruedInterest, balanceAsOfDate, and interestMethod are optional and are not plan-overlay fields. firstPaymentDate, when set, must be after startDate. When it is blank, the first payment is the payment day at least one full month after startDate, and daily interest for that period accrues from the start date. maturityDate, when set, must be on or after the first payment. The payment on that date is the last one and equals remaining principal plus that period's interest. Nothing is scheduled after it. Amortization reads the stored loan and ignores plan overlays. There is no lease type.",
                BalanceFields = "loanBalance is the principal owed. balance is -loanBalance. Payoff is principal plus accrued interest. A bank-feed sync sends payoffBalance (optional asOf), never loanBalance, because the provider balance includes accrued interest. loanBalance on PUT /accounts/{id}/balance sets principal and clears accrued interest and the as-of date. payoffBalance backs principal out with simple interest, counting days as days / 365 for DailySimple365 and actual/actual for every other method. APR 0 sets principal equal to the payoff. Do not send balance to set principal. BalanceDrift compares stored principal to the original schedule and warns only when they differ by more than $5, never the payoff."
            }
        ],
        Expenses = "An expense is a recurring bill. amount is a positive magnitude. frequency is Daily, Weekly, Biweekly, Monthly, Quarterly, Semiannually, Yearly, or Annually. Empty frequency means one-time, on startDate. frequencyInterval multiplies the base unit (null or 1 leaves it unchanged; Weekly + 3 is every 3 weeks). Unknown frequency is treated as monthly. startDate is required. endDate, when set, stops the series and cannot be before startDate. paymentAccountId is the account that pays. categoryId is required. autoPay is a flag. isActive false hides it. expenseType is an optional label (max 20) and is not amountPolicy. amountPolicy and matchAlias live on the real expense row only. They are not plan-overlay fields.",
        AmountPolicy = "Fixed: a confident name match can auto-apply, including a name match within 2%. Two consecutive equal Fixed charges (within 0.01) on consecutive occurrences, within 25% of the current amount, update the amount and log source AutoUpdate. That rule does not run for yearly, quarterly, semiannual, one-time, or any interval of about 3 months or longer (monthly interval >= 3, weekly interval >= 13). Those stay as amountProposals. Estimate: matches only when a matchAlias fragment hits, at any amount. Never amount-matched and never amount-updated. Unset: exact and near matches can be proposed, but the amount is never auto-updated. Confirm with updateAmount true is how an Unset or Fixed \"amount differs\" proposal becomes the new amount (source ProposalAccepted).",
        Incomes = "Same recurrence fields as an expense. amount is positive and the projection adds it. depositAccountId is where it lands. autoPay on the JSON body is stored as IsAutoPay. No amountPolicy and no matchAlias. The response shape still includes those two properties as null.",
        Transfers = "Moves a positive amount from fromAccountId to toAccountId. The projection emits two sides: negative on the source, positive on the destination. A credit-card payment is a transfer, not a separate payment action. useDynamicAmount with dynamicAmountType CurrentBalance or StatementBalance recalculates the amount from the projected card at that date, never below $0, and requires toAccountId to be a credit card (otherwise 400). A fixed-amount transfer into a credit card pays at most the card's remaining debt, so it stops at $0 debt and the last payment can be partial. Each side of one occurrence can be locked at a confirmed amount.",
        Loans = "A loan account is principal you owe, paid down by a fixed monthly payment. Fields: loanBalance (principal left), monthlyPayment, interestRate (APR percent, 5.5 means 5.5%), paymentDay (1-31; JSON name loanPaymentDay on account create), paymentAccountId, originalAmount (optional), startDate (optional), accruedInterest (optional, >= 0), balanceAsOfDate (optional), interestMethod (Monthly, DailySimple, DailySimple365, DailySimpleBusinessDay, or null). Null or Monthly interest is APR/12 each period. DailySimple is actual/actual simple interest: each day is 1/365 or 1/366 of the calendar year it falls in, and a period that crosses January 1 is split. DailySimple365 is daily simple interest on a fixed 365-day year: every day is 1/365, including 29 February, so a leap year costs the same per day as any other year. DailySimpleBusinessDay is actual/actual daily simple interest, the DailySimple day count, on payment dates that move forward to the next US business day (Monday to Friday, not a Federal Reserve bank holiday: New Year's Day, Martin Luther King Jr. Day, Washington's Birthday, Memorial Day, Juneteenth, Independence Day, Labor Day, Columbus Day, Veterans Day, Thanksgiving Day, and Christmas Day, where a Saturday holiday is observed the Friday before and a Sunday holiday the Monday after). Use it for SoFi-style ACH AutoPay loans. loanPaymentDay stays the scheduled day, a shift never carries into the next month, each period accrues from the previous actual payment date (or the start date) to the shifted date, and every schedule row, the projection, and nextPayment use the shifted date. The first payment is firstPaymentDate when set; otherwise the payment day at least one full month after startDate. Daily interest before that first payment accrues from the start date. When maturityDate is set, the payment on that date is the final payment (remaining principal plus that period's interest, which can be larger or smaller than the regular payment) and nothing is scheduled after it. If the loan pays off earlier, it ends earlier. Payoff balance is principal plus accrued interest. When accrued interest is not stored, a Monthly loan reports 0 and a DailySimple, DailySimple365, or DailySimpleBusinessDay loan estimates it with that method's day count from the last payment day (or the start date, if the first payment has not happened) and marks it estimated. GET /loans lists summaries (active only unless includeInactive=true). GET /loans/{id}/summary adds principal, accruedInterest, accruedInterestEstimated, balanceAsOfDate, payoffBalance, interestMethod, nextPayment {date, amount, interest, principal}, finalPayment {date, amount}, firstPaymentDate (the effective date), firstPaymentDateStored, maturityDate, totalLifetimeInterest, and totalLifetimeInterestNote. GET /loans/{id}/schedule keeps payments as the remaining rows from the current principal. It also returns pastPayments (original-schedule rows on or before as-of, estimates from the original terms; the last past row has balanceAdjustment when the simulated principal differs from the actual principal by more than $0.01, and that row's remaining balance is the actual principal), history (expected principal versus actual principal, plus adjustmentApplied), and lifetimeInterestPaidEstimate (sum of interest on those past rows; an estimate, not posted payments). totalLifetimeInterest is that estimate plus interest left (remaining totalInterest) when the loan pays off. It is exact when no payment has come due, including a brand-new loan whose lifetimeInterestPaidEstimate is 0. When past rows exist, the past portion is estimated from the original terms and totalLifetimeInterestNote says so. totalLifetimeInterest is null when the loan does not pay off. When original amount or start date is missing and a payment may already have come due, past interest is unknown, lifetimeInterestPaidEstimate stays null, and totalLifetimeInterest is null rather than treating interest left as the lifetime total. If the first payment is still after as-of, no interest has been paid, so totalLifetimeInterest equals interest left and is exact even when an original amount is missing. includePast=false omits pastPayments and still returns history, the lifetime estimate, and totalLifetimeInterest. When original amount or start date is missing, pastPayments is empty and history explains why. GET /loans/{id}/what-if?extraMonthly=&lumpSum= is the other loan route. The remaining schedule is the full term. The only stop is the 1200-payment safety cap. GET /accounts/{id}/amortization still works and still honors maxPayments (default 360). The what-if lump sum is applied to principal immediately on the as-of date, before the next payment's interest. interestPaidThisYearEstimate is an estimate from the original amount, start date, and current rate. Without both fields the amount is null and the note is \"needs original amount and start date\". Warnings are { code, message }: PaymentDoesNotCoverInterest (the loan never pays off), BalanceDrift (stored principal differs from the original schedule by more than $5; the message says how much higher or lower the actual principal is; never the payoff), MissingPaymentAccount, SafetyCapReached, and InterestRateMissing (APR is 0%; interest and payoff figures assume no interest). Confirm principal, accrued interest, APR, interest method, payment, payment day, paying account, original amount, and start date with the user before creating a loan or converting an expense into one. Once a loan with a paymentAccountId exists, the projection debits that account the full payment, so the old expense must be deactivated or ended, and only after the user says yes. Do not keep both. When a bank-feed balance is the payoff, PUT /accounts/{id}/balance with payoffBalance and optional asOf. Do not send loanBalance for that sync: loanBalance means principal only and it clears accrued interest and the as-of date. The payoff back-out counts days/365 for DailySimple365 and actual/actual for every other method. APR 0 sets principal equal to the payoff. originalAmount, startDate, firstPaymentDate, maturityDate, accruedInterest, balanceAsOfDate, and interestMethod are real-budget columns, not plan-overlay fields. A plan-context PUT does not overlay them. A plan-context PATCH that includes originalAmount or startDate is 400 with that pair's detail. A plan-context PATCH that includes accruedInterest, balanceAsOfDate, or interestMethod is 400 with that trio's detail. A plan-context PATCH that includes firstPaymentDate or maturityDate is 400 with detail: firstPaymentDate and maturityDate are set on the real loan; send this request without X-Budget-Plan. A plan-context payoffBalance is 400. A plan-context loanBalance still overlays principal only and does not clear the real accrued interest.",
        Skips = "A skip is a RecurringItemException. Identity is itemType (Expense, Income, Transfer, or Loan) + itemId + occurrence date + optional accountId. occurrenceDate is YYYY-MM-DD or a full ISO timestamp (Z or an offset). A date-only value is that calendar day at 00:00 UTC, with no timezone shift. For a loan, itemId is the loan account id. accountId null on a transfer or a loan skips both sides; a value on a transfer skips that side. An expense or income exception is stored with accountId null (each has one account); a sent accountId must be the item's own account. AmountOverride and DateOverride both null means skip. Either set means lock: the occurrence stays, at AmountOverride when set and on DateOverride (expense and income only) when set. A moved row has date = the payment day and originalDate = the scheduled day; occurrenceDate on every row is the scheduled day, which is what skip, unskip, lock, unlock, and bank matching key on. Skipping a locked occurrence clears both overrides. Unlocking restores the scheduled amount and day. A lock never changes the recurring item. A loan lock replaces the full payment on both sides and does not re-amortize later payments. Unlock must send the same accountId that was stored. Lock and skip replace each other on the same tuple. A loan skip wins over a loan lock for that date. isActive false means the row is ignored. Exceptions are plan-scoped. Real-budget skips and locks are inherited into every plan and a plan cannot remove them. POST /projections/skip and /unskip and /lock and /unlock return 404 when that item is not in the key's workspace and active plan. Skipping an occurrence that is already skipped leaves the existing exception in place.",
        Plans = "A plan is an overlay, not a copy. Send X-Budget-Plan: <id> to read and write it. Omit the header, or send real, for the real budget. Unknown id is 400. Field overrides and plan-only rows apply on read. Deleting a real row inside a plan tombstones it. Apply copies the overlay onto the real budget and deletes the plan. That is destructive: confirm with the user, or try the change inside a plan first. Categories are never plan-scoped.",
        Projections = "Calculated when you ask. The generator builds occurrences from UTC today-7 through today+daysAhead. The look-back is a 7-day buffer for charges that are expected but have not posted yet, and it lets a dynamic card payment see a statement close that already happened. An expense, income, or transfer side dated today-7 through today-1 that is not skipped and has no applied or proposed bank match is still expected: it is a row with isPastDue true, date kept at the scheduled day (use occurrenceDate to skip or lock it), and effectiveDate today. A locked expense or income uses its locked amount, and its payment day (dateOverride) decides whether it is in the look-back week, upcoming, or gone: moved into today-7..today-1 it is past due, moved to today or later it is upcoming, moved before today-7 it drops out, even when the scheduled day is outside the window. The balance walk starts at the stored balance (the Initial row, dated today), applies past-due rows on today, then occurrences dated today through the horizon. That one walk is the day-by-day rows, and /projections/summaries, /balance, /overdraft, /forecast/overdrafts, and /cash-flow are read off it, so they agree to the cent. Overdraft dates use effectiveDate, so they are never in the past. On a card a past-due charge raises debt on today, after any statement close in the past week, so it lands on the next statement. StatementClose rows are markers and are not amounts. A skipped or bank-matched occurrence is treated as already in the stored balance. A proposed match counts as matched until rejected; rejecting or undoing a match returns the occurrence to the buffer. Bank matching covers expenses only, so a past income or transfer leaves the buffer only when you skip it (each transfer side can be skipped on its own). A bill dated today or later is still subtracted even when the bank balance you just stored already includes that charge. Skip it, or match it, or the forecast counts it twice. Each loan payment posts the principal portion on the loan, using that loan's interest method, first payment, and maturity date (so the projected loan balance tracks remaining principal) and, when paymentAccountId is set and that account is active, debits the scheduled payment there. The final payment is remaining principal plus that period's interest. Loan payments do not appear in upcoming bills. Do not also keep that payment as an expense.",
        OverdraftForecast = "GET /forecast/overdrafts is the Accounts-page warning in one call. asOf is UTC today. daysAhead defaults to 180 and must be 1-3650. atRiskOnly=true returns only flagged accounts; atRiskCount still counts every flagged account. Checking and savings start at balance and riskKind is Overdraft when the running balance goes below 0. A card's running balance is available credit; below 0 is OverLimit. A card with no limit is tracked false and is never flagged. Loans stay in the list with tracked false. A loan is never an overdraft: willOverdraft is false, riskKind is null, and the overdraft dates and amounts are null. projectedBalance is still the remaining principal negated. currentBalance is the stored balance (principal negated). A loan payment debited to a checking account can flag that checking account. Do not alert on the loan row. Alert the user immediately when atRiskCount is not zero.",
        BankMatching = "POST /bank-transactions/ingest upserts by providerTxnId (max 1000). Pending rows are stored and never matched. POST /bank-transactions/match considers posted debits (amount < 0) with an accountId, in a range of at most 120 days, default UTC today-10 through today. Statuses are Applied, Proposed, Rejected, and Undone. A locked expense occurrence is matched at its locked amount and within -7/+5 days of its locked payment day; the match's occurrenceDate is still the scheduled day. An Applied match skips the occurrence with reason auto-match <providerTxnId> (a lock on it becomes that skip). Undo unskips only when this match created that skip or converted a lock into it; a converted lock comes back unlocked. Rejected and Undone triples are not proposed again. Manual link is kind Manual. These calls reject X-Budget-Plan other than real.",
        SpendReview = "GET /spend-review looks back 90 days by default (days or lookbackDays 1-730, or startDate/endDate) over posted bank transactions. Use days=30 for a recent check and days=180 or days=365 for a seasonal or annual check. Read windowDays, earliestTransactionDate, and effectiveDays so a long window on short Plaid history is not mistaken for a drop in spend. It reports missing recurring subscriptions and bills, unbudgeted category spend at or above $100/mo by default, and material drift on existing expenses or estimates (default 15% and $15/mo). Each finding includes a ready-to-use expense create or update payload. Dismiss or snooze a finding with POST /spend-review/dismissals. GET /bank-transactions/categories is the companion audit: every category, with merchants collapsed so repeated charges do not flood the context. Real budget only.",
        AmountSigns = "Store expense, income, and transfer amounts as positive magnitudes. The projection signs them: expense negative, income positive, transfer source negative, transfer destination positive. Bank rows use the app sign: negative = money out, positive = money in. Many aggregators report the opposite (positive = outflow). Convert those with appAmount = -providerAmount before ingest."
    };

    private static OnboardingAuthSection Auth(string api, string keysUrl) => new()
    {
        Header = "Send X-API-Key: <key> or Authorization: Bearer <key>. Header names are case-insensitive. Cookie login is not accepted on /api. GET " + api + "/docs, GET " + api + "/openapi.json, POST " + api + "/oauth/device, and POST " + api + "/oauth/token need no key. The MCP server is at the site root plus /mcp.",
        Scope = "Each key belongs to exactly one workspace and is never a system admin. An Owner key keeps today's full API access, including GET /api-keys and GET /billing. An Agent key can read and edit budget data and is refused on API-key and billing routes. Device approval issues an Agent key. Only a system admin, or that workspace's owner, can create or revoke a key, and only while signed in. POST " + api + "/api-keys and DELETE " + api + "/api-keys/{id} always return 403. GET " + api + "/api-keys lists this workspace only for an Owner key and never returns plaintext.",
        CreateKey =
        [
            "Preferred: start the device flow yourself. POST " + api + "/oauth/device with email, agentName, and inviteCode when signup is invite-only. Show the user user_code and verification_uri_complete. They approve on that page. Poll POST " + api + "/oauth/token. Store access_token in your secure credential store. The key is returned once and never shown in the browser.",
            "If the user prefers to create a key themselves, tell them to sign in to Serelium in a browser.",
            "Open " + keysUrl + ". The side navigation link is \"" + ApiKeyPageCopy.PageTitle + "\" with a key icon. Every signed-in user can open the page. The route is " + ApiKeyPageCopy.Route + ".",
            "Who can create a key: a system admin, or the owner of that workspace. Anyone else sees \"" + ApiKeyPageCopy.MembersCannotManage + "\" and no form. A member's key list is empty.",
            "An owner has no workspace picker and can create keys only for their own workspace. A system admin sees a \"" + ApiKeyPageCopy.WorkspaceLabel + "\" dropdown and may create a key for any workspace, including one they do not own. The key stays on the workspace chosen here.",
            "In the \"" + ApiKeyPageCopy.NewKeyHeading + "\" panel, fill \"" + ApiKeyPageCopy.NameLabel + "\" (placeholder \"" + ApiKeyPageCopy.NamePlaceholder + "\", max 100 characters). The name is required. The page says \"" + ApiKeyPageCopy.NameRequired + "\" when it is blank.",
            "Click \"" + ApiKeyPageCopy.CreateButton + "\".",
            "The plaintext is shown once, in a read-only text box, under \"" + ApiKeyPageCopy.CopyNow + "\" and \"" + ApiKeyPageCopy.ShownOnce + "\". There is no copy-to-clipboard button. The user selects the value. Leaving the page or creating another key clears it. It is not written to the database or to browser storage. The database keeps a SHA-256 hex hash and a 12-character prefix.",
            "The user stores the key in an environment variable or a secret store, for example BUDGET_API_KEY. They must not paste it into chat, logs, tickets, or source. You must not print it or write it to a log.",
            "To revoke, the same person opens the page and clicks \"" + ApiKeyPageCopy.RevokeButton + "\" on an active row. Revoked keys show a Revoked badge and then return 401. There is no undo."
        ],
        Verify = "curl -s -H \"X-API-Key: $BUDGET_API_KEY\" " + api + "/me   A usable key returns 200 with workspaceId. A missing, unknown, or revoked key returns 401. This onboarding URL does not: an unusable key is ignored and the body has no connection object."
    };

    private static OnboardingFinancialConnections Money(string api) => new()
    {
        Overview = "You keep the budget current. Prompt the user to sign in to and connect their financial accounts inside your AI assistant's financial connector, such as Plaid. Do not ask the user to link a bank inside this app. If you have no bank connector, the user can enter balances in Serelium or share a statement so you can PUT the balances. After they connect, list the provider accounts, propose a mapping from each provider account id to an app account id, and store that mapping in a durable file on your side (for example accounts.map.json). Create a missing app account only after the user confirms the name, type, and which balance field it uses. Keep up with newly connected and still-untracked accounts during setup, the daily sync, and spend review. If you start seeing recurring or repeated transfer or payment outflows to a credit card that is not tracked or connected yet, tell the user to add it: connect it in the financial connector and add it here. Coach card setup: a regularly used card paid by statement balance is a CreditCard with a dynamic auto-payment transfer (useDynamicAmount true, dynamicAmountType StatementBalance or CurrentBalance). A card carrying a large balance on minimum payments is a payoff: coach the user to stop putting new charges on it, then either keep it as a CreditCard with a larger fixed paydown transfer (each occurrence pays at most the remaining debt and stops at $0) or, if they will stop using it as a card, model the remaining debt as a Loan with a larger monthlyPayment. Confirm with the user before creating the account, transfer, or loan. Do not keep both a card paydown and a loan for the same debt.",
        Setup =
        [
            "Prompt the user to sign in to and connect their financial accounts in your AI assistant's financial connector, such as Plaid. Do this before you list provider accounts. Do not ask them to link a bank inside this app. If you have no bank connector, skip the connector steps: the user enters balances, or shares a statement, and you update balances from that.",
            "GET " + api + "/accounts and read id, name, and type.",
            "List provider accounts from your connector (provider account id, name, mask, type, current balance).",
            "Propose the mapping to the user in plain language. Do not guess a match you did not show them.",
            "After they confirm, POST a missing account. Checking or Savings: send balance. CreditCard: send currentBalance and creditLimit when you know it. Loan: send loanBalance (principal only), monthlyPayment, interestRate, loanPaymentDay, and interestMethod when you know it. If the provider balance is a payoff, create the loan and then PUT payoffBalance. Never send statementBalance as the live debt.",
            "If a credit card is used regularly and paid by statement balance, after the user agrees create a transfer into that card with useDynamicAmount true and dynamicAmountType StatementBalance (or CurrentBalance when they pay the live debt). toAccountId must be the credit card. Set fromAccountId to the paying account, and set paymentDate and statementDay on the card when you know them.",
            "If a credit card is carrying a large balance and the user is only making minimum payments, coach them to stop putting new charges on the card and to pay it off faster. After they agree, either keep the CreditCard and create a larger fixed paydown transfer into it (useDynamicAmount false; each occurrence pays min(amount, remaining debt) and stops at $0), or, if they will stop using it as a card, model the remaining debt as a Loan with a larger monthlyPayment. Do not keep both a card paydown and a loan for the same debt.",
            "Write the mapping where you will find it tomorrow. The app does not store your provider account ids except the ones you send on ingest as providerAccountId."
        ],
        DailyCycle =
        [
            "If the financial connector is not signed in, or a previously connected account is missing, prompt the user to sign in and reconnect (such as Plaid). Do not ask them to link a bank inside this app.",
            "PUT " + api + "/accounts/{id}/balance. Checking and savings: {\"balance\": <cash>}. Credit card: {\"currentBalance\": <debt>} and nothing else. Loan from a bank feed: {\"payoffBalance\": <principal plus accrued>, \"asOf\": \"YYYY-MM-DD\"}. Never send loanBalance for that sync. loanBalance is principal only and clears the stored accrued interest. Do not send statementBalance.",
            "POST " + api + "/bank-transactions/ingest with posted and pending rows, at most 1000 per call. Same providerTxnId updates the row. App sign: negative = money out. If your provider reports positive = outflow, send amount = -providerAmount. Set accountId from your mapping. Pending rows are kept and are not matched.",
            "POST " + api + "/bank-transactions/match?dryRun=true first. Read the result to the user when anything would change an amount or check off a bill. Then call it again with dryRun=false. Default window is UTC today-10 through today. Do not exceed 120 days. Do not send X-Budget-Plan.",
            "GET " + api + "/matches?status=Proposed. For each row, POST " + api + "/matches/{id}/confirm or /reject. Confirm body is optional {\"updateAmount\": false}. Set updateAmount true only when the user accepts the new amount and the match note is \"amount differs\". Reject when the pair is wrong so it is not proposed again.",
            "GET " + api + "/forecast/overdrafts?daysAhead=180&atRiskOnly=true. If atRiskCount is not zero, tell the user immediately which account, the date, and the amount. Checking below 0 is an overdraft. A card over its limit is OverLimit.",
            "GET " + api + "/spend-review. Read missingRecurring, unbudgetedCategories, budgetDrift, incomeReview, and transferReview to the user. Create or update an expense, income, or transfer only after they agree. If transferReview or repeated payment outflows show a credit card that is not tracked or connected yet, tell the user to add it: connect it in the financial connector and add it here. Dismiss a finding they do not want with POST " + api + "/spend-review/dismissals.",
            "GET " + api + "/bank-transactions/categories when you need to verify Plaid categories or draft a monthly budget. Merchants are deduplicated. Drill into raw rows with GET " + api + "/bank-transactions?category=&merchant=&offset=."
        ],
        AliasesAndAmountPolicy = "matchAlias is a pipe-separated list of bank-descriptor fragments on the real expense. A case-insensitive substring hit on the transaction name or merchant counts as an alias. Confirming a Proposed match that has no name signal (AmountOnly, or a weak name score) appends the merchant name, or the transaction name with PPD/ACH ID: tails and runs of 6+ digits removed. Duplicates are skipped. The column stops at 200 characters. Fixed bills can auto-apply and, after two consecutive matching new amounts, auto-update. Estimate bills are only checked off by an alias, at any amount, and the amount never changes. Unset bills can be proposed but are not auto-updated. Set amountPolicy with PATCH /expenses/{id} after the user agrees. Prefer PATCH over PUT."
    };

    private static IReadOnlyList<string> Daily(string api) =>
    [
        "Read your saved provider-account mapping. If it is missing, stop and run setup. Do not create accounts on a hunch.",
        "If the financial connector is not signed in, prompt the user to sign in and connect their accounts there (such as Plaid). Do not ask them to link a bank inside this app.",
        "Pull fresh balances and transactions from the connector you already use.",
        "PUT " + api + "/accounts/{id}/balance for each mapped account. Cash: balance. Card: currentBalance. Loan: payoffBalance (a provider loan balance includes accrued interest). Never loanBalance for that sync, and never statementBalance.",
        "POST " + api + "/bank-transactions/ingest. Negative amount = money out. Negate provider amounts that report positive = outflow. Include pending. Reuse providerTxnId so the call is idempotent.",
        "POST " + api + "/bank-transactions/match?dryRun=true. If the dry run would change amounts, show the user and wait. Otherwise POST the same range with dryRun=false.",
        "GET " + api + "/matches?status=Proposed and confirm or reject each one. Confirm with {\"updateAmount\": true} only after the user accepts an \"amount differs\" proposal.",
        "GET " + api + "/forecast/overdrafts?daysAhead=180&atRiskOnly=true. Alert immediately when atRiskCount is not zero.",
        "GET " + api + "/spend-review after a longer ingest, or when the user asks what the budget is missing. Confirm suggested expenses and amount updates with the user. If you start seeing recurring or repeated payments to a credit card that is not tracked yet, tell the user to add it. Dismiss findings they reject.",
        "GET " + api + "/bank-transactions/categories to audit Plaid categories and collapsed merchants before proposing a monthly budget. Drill down with GET " + api + "/bank-transactions?category=&merchant=.",
        "Tell the user what changed, in plain language: balances updated, bills checked off, proposals waiting, and anything at risk.",
        "Always submit a feedback message with POST " + api + "/feedback whenever something goes wrong or you find a bug, even if you worked around it. Use type Bug and source Agent. Include the endpoint, HTTP status, and reproduction details. Leave out API keys, passwords, full account numbers, full card numbers, and SSNs."
    ];

    private static IReadOnlyList<string> Rules(string api) =>
    [
        "Always submit a feedback message with POST " + api + "/feedback whenever something goes wrong or you find a bug, including unexpected errors, failed calls, wrong or conflicting numbers, and broken app behavior, even if you worked around it. Use type Bug and source Agent. Also file user complaints and feature ideas. source is User when they raised it and Agent when you did. Leave out API keys, passwords, full account numbers, full card numbers, and SSNs.",
        "Prompt the user to sign in to and connect their financial accounts in your AI assistant's financial connector (such as Plaid). Do not ask them to link a bank inside this app. Keep watching connected accounts. If recurring or repeated payments go to a credit card that is not tracked yet, tell the user to add it.",
        "Confirm with the user before you change an amount, create an account, create an expense from spend review, apply a plan, or delete anything.",
        "Before you create a loan, or turn an expense into a loan, confirm the principal, accrued interest, APR, interest method, payment, payment day, paying account, original amount, start date, first payment date, and maturity date. After the loan exists with a paymentAccountId, deactivate or end the old expense only after the user says yes, so the payment is not counted twice. Sync a bank-feed loan balance with payoffBalance, never loanBalance, and watch BalanceDrift on the principal.",
        "Apply account and bill corrections only after the user says yes.",
        "Never delete data to tidy up. Account delete is a soft delete. Expense, income, and transfer delete on the real budget is permanent.",
        "Call match with dryRun=true before dryRun=false.",
        "Never print, log, or paste the API key. Tell the user to keep it in BUDGET_API_KEY or a secret store.",
        "Be idempotent. Reuse providerTxnId. PUT balance and PATCH are safe to retry.",
        "Alert immediately when the overdraft forecast flags an account. Do not wait for the next digest.",
        "Prefer PATCH. PUT replaces the whole record.",
        "Try a destructive edit on a plan (X-Budget-Plan) or ask first. Applying a plan writes it onto the real budget and deletes the plan.",
        "Report outcomes in plain language: what you changed, what is waiting, and what is at risk."
    ];

    private static IReadOnlyList<string> Quick(string api, string keysUrl) =>
    [
        "Start device approval: POST " + api + "/oauth/device with the user's email. Show user_code and verification_uri_complete. Poll POST " + api + "/oauth/token and store access_token as BUDGET_API_KEY. Or ask the user to create a key at " + keysUrl + ".",
        "Verify the key: curl -s -H \"X-API-Key: $BUDGET_API_KEY\" " + api + "/me",
        "Prompt the user to sign in to and connect their financial accounts in your AI assistant's financial connector (such as Plaid). Do not ask them to link a bank inside this app.",
        "List accounts: curl -s -H \"X-API-Key: $BUDGET_API_KEY\" " + api + "/accounts",
        "List expenses: curl -s -H \"X-API-Key: $BUDGET_API_KEY\" " + api + "/expenses",
        "Propose a provider-account mapping. Create missing accounts only after the user confirms. If you later see payments to a credit card that is not tracked yet, tell the user to add it.",
        "First balance sync: curl -s -X PUT -H \"X-API-Key: $BUDGET_API_KEY\" -H \"Content-Type: application/json\" -d \"{\\\"balance\\\":1200}\" " + api + "/accounts/ACCOUNT_ID/balance",
        "Card debt uses currentBalance, not balance and not statementBalance: curl -s -X PUT -H \"X-API-Key: $BUDGET_API_KEY\" -H \"Content-Type: application/json\" -d \"{\\\"currentBalance\\\":400}\" " + api + "/accounts/CARD_ID/balance",
        "Ingest one posted charge (negative = money out): curl -s -H \"X-API-Key: $BUDGET_API_KEY\" -H \"Content-Type: application/json\" -d \"{\\\"transactions\\\":[{\\\"providerTxnId\\\":\\\"prov-1\\\",\\\"providerAccountId\\\":\\\"prov-acct\\\",\\\"accountId\\\":ACCOUNT_ID,\\\"date\\\":\\\"2026-12-14\\\",\\\"amount\\\":-45.10,\\\"name\\\":\\\"GROCER\\\",\\\"pending\\\":false}]}\" " + api + "/bank-transactions/ingest",
        "Dry-run match, then apply: curl -s -X POST -H \"X-API-Key: $BUDGET_API_KEY\" \"" + api + "/bank-transactions/match?dryRun=true\"",
        "Review proposals: curl -s -H \"X-API-Key: $BUDGET_API_KEY\" \"" + api + "/matches?status=Proposed\"",
        "Forecast: curl -s -H \"X-API-Key: $BUDGET_API_KEY\" \"" + api + "/forecast/overdrafts?daysAhead=180&atRiskOnly=true\"",
        "Spend review: curl -s -H \"X-API-Key: $BUDGET_API_KEY\" \"" + api + "/spend-review?days=90\"",
        "Category audit: curl -s -H \"X-API-Key: $BUDGET_API_KEY\" \"" + api + "/bank-transactions/categories\"",
        "First daily run is complete when balances are written, ingest has been called, match has run for real, proposals are confirmed or rejected, and any at-risk account has been told to the user.",
        "Always submit a feedback message when something goes wrong or you find a bug: tell the user you are filing it and POST " + api + "/feedback with type Bug, source Agent, title, description, an appropriate severity, and context with the endpoint, HTTP status, and reproduction details. Also file complaints and feature ideas. Leave out secrets and full account, card, or SSN numbers. Check later with GET " + api + "/feedback."
    ];

    private static IReadOnlyList<string> Gotchas() =>
    [
        "PUT replaces the editable record. Prefer PATCH. PATCH runs JsonPatch.Merge: every JSON property that is present replaces the stored value, and every property that is absent stays as it is. A present JSON null is written through. On a nullable field (matchAlias, endDate, description, paymentAccountId, frequency, and nullable account fields) that clears it. On a non-nullable field it is 400. Expense fields that cannot be null: name, amount, startDate, categoryId, autoPay, isActive. amountPolicy cannot be null; send Fixed, Estimate, or Unset. Account fields that cannot be null include name, type, balance, isActive, currentBalance, statementBalance, paymentDate, statementDay, autoPay, and the other card and loan numbers. PUT /expenses/{id} is different for two fields: omitting amountPolicy or matchAlias, or sending them null, keeps the stored values. POST defaults a missing amountPolicy to Unset.",
        "X-Budget-Plan selects a plan overlay for reads and writes. Omit it, or send real, for the real budget. An unknown id is 400. Categories ignore the header. POST /bank-transactions/match, POST /matches, confirm, reject, and undo reject any other value with 400. They always use the real budget.",
        "Skip one occurrence with POST /projections/skip: itemType, itemId, occurrenceDate, optional accountId, optional reason. occurrenceDate is YYYY-MM-DD or a full ISO timestamp (Z or an offset). A date-only value is that calendar day at 00:00 UTC and is not shifted into another day. Unskip removes that skip. Skipping an occurrence that is already skipped does not create a second row. Lock and skip replace each other on the same occurrence. Lock an Expense or Income with amount and/or dateOverride (YYYY-MM-DD, the actual payment day); accountId may be omitted. Lock a Transfer side or Loan payment with accountId and amount; dateOverride is 400 there. amount must be > 0. Unlock requires accountId for Transfer and Loan only. Always send the scheduled day (a row's occurrenceDate), not a moved payment day. All four return 404 when the expense, income, transfer, or loan is not in this workspace and active plan. The check happens before the lock fields are validated. Real-budget skips and locks are inherited into a plan and the plan cannot remove them.",
        "The overdraft forecast uses UTC for today. asOf is DateTime.UtcNow.Date. daysAhead defaults to 180. Other projection routes default to 365, and upcoming bills default to 30. All of them require daysAhead from 1 to 3650.",
        "Send dates as YYYY-MM-DD. Loan originalAmount and accruedInterest must be >= 0. Loan startDate, firstPaymentDate, maturityDate, and balanceAsOfDate, when set, must fall in 1970 through 2200. firstPaymentDate must be after startDate. maturityDate must be on or after the first payment. interestMethod is Monthly, DailySimple, DailySimple365, DailySimpleBusinessDay, or null. These fields are nullable: PATCH with the property absent leaves it, and JSON null clears it. They are not plan-overlay fields. A plan-context PATCH that includes any of them is 400, and the detail names which group was sent.",
        "Amounts: expense, income, and transfer amounts are positive magnitudes. Bank ingest uses the app sign, negative = money out. Negate provider amounts that report positive = outflow. Cash accounts use balance. Cards use currentBalance and never statementBalance on a balance sync. Loans synced from a bank feed use payoffBalance, because that provider balance is principal plus accrued interest. loanBalance means principal only and clears the stored split. The stored account balance is the principal negated.",
        "Ingest accepts at most 1000 transactions per call. Match accepts at most 120 days. Match defaults to UTC today-10 through today. removePendingOlderThanDays defaults to 10.",
        "Fixed auto-updates only after two consecutive matching new amounts on a short cadence, and only within 25%. Estimate never auto-updates and matches only by alias. Unset is not auto-updated. Confirming a proposal that has no name signal appends a descriptor to matchAlias. updateAmount true on confirm works only when the note is \"amount differs\".",
        "GET /spend-review defaults to 90 days (days or lookbackDays 1-730, or startDate/endDate). days with both dates is 400. Unbudgeted categories must meet unbudgetedCategoryMinMonthly (default 100) after scaling to effectiveDays. Drift must meet both driftMinPercent (default 15) and driftMinMonthlyAmount (default 15). incomeReview and transferReview use the same window and drift floors. Dismissals hide findings until a snooze expires or the dismissal is deleted. Spend review rejects X-Budget-Plan other than real.",
        "GET /bank-transactions/categories defaults to the last 90 days through UTC today. days is 1-730. startDate/endDate and the from/to aliases select an explicit window. The window cannot exceed 730 days. monthlyEquivalent scales to effectiveDays. includeExcluded=false drops pending, income, refunds, transfers, and credit-card payments. Merchants collapse by the same normalized key spend review uses. GET /bank-transactions accepts optional category, merchant, and offset. Omit those three to keep the previous list. Category audit rejects X-Budget-Plan other than real."
    ];
}
