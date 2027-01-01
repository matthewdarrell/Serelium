# Budget API (v1)

New agents start at `GET /api/v1/docs` (or the identical alias `GET /api/v1/onboarding`). No API key. The response explains the app, how the user creates a key on the signed-in API Keys page, every `/api/v1` route, how to prompt the user to connect financial accounts in the agent's connector, and how to keep bank balances and transactions current. `?format=markdown` or `Accept: text/markdown` returns `text/markdown; charset=utf-8` from the same document. A valid `X-Api-Key` adds `connection` with `keyValid`, `workspaceId`, and `workspaceName` only. An invalid key is ignored and the response stays anonymous (still 200, no `connection`). The URL does not return user data, workspace rows, secrets, or environment values. Example URLs in the body use the request's scheme, host, and `PathBase` (`X-Forwarded-Prefix`).

When `Saas:Enabled` is true, that same document adds a Hosted service section and absolute URLs use `Saas:PublicBaseUrl` when it is set. The section tells a new user's agent how a human signs up, verifies email, and resets a password on the web (there is no signup API); how the owner opens Checkout and the Customer Portal at `/billing`; what each subscription status means; the 402 ProblemDetails shape when writes are blocked and what still works (GET, Dashboard export, feedback, UI key revoke); how the owner creates a key at `/api-keys` (the API still cannot create or revoke one); how to prompt the human to connect financial accounts in the agent's connector; `GET /api/v1/billing`; auth and API rate limits and the 429 `Retry-After` response; that one workspace cannot read another; where to file feedback; and that `/terms` and `/privacy` are DRAFT. `GET /api/v1/me` then also returns `subscriptionStatus` and `writesAllowed`. When the flag is off, that section is absent and the personal document stays as it is. The document still names no tenant, count, key, email, or Stripe id.

Adding a `/api/v1` route requires adding it to `OnboardingCatalog` in the same change. `ApiOnboardingTests` fails if a registered `/api/v1` route is missing from that catalog, or if the catalog names a route that is not registered. `GET /api/v1/openapi.json` is excluded from that check. It stays the other anonymous `/api` route. The feedback routes below are in that catalog. A new route that is not added there fails the suite.

JSON API for an agent that holds a user's API key. It calls the same Application services as the Blazor UI, so workspace filters, plan overlays, and balance rules match the pages.

Base path: `/api/v1`. Behind the public site the prefix is `/budget`, so the URL is `https://athenity.ddns.net/budget/api/v1/...`. On the LAN there is no prefix: `http://budget.local/api/v1/...` or `http://localhost:8091/api/v1/...` for staging.

Discovery: `GET /api/v1/docs` (no API key; this is the entry point), the identical alias `GET /api/v1/onboarding`, and `GET /api/v1/openapi.json` (no API key). Every other `/api` route requires a key.

## Docs version

`X-Serelium-Docs-Version` is global across the entire app, not per-endpoint. It bumps whenever new APIs or recommended workflows ship. Every `/api/v1/*` response, including `/docs`, `/onboarding`, `/me`, `/accounts`, `/expenses`, `/bank-transactions`, `/bank-transactions/ingest`, `/forecast/overdrafts`, and `/spend-review`, also sends `X-Serelium-App-Version` and `X-Serelium-Docs-Url` (the path to `/api/v1/docs`, with `PathBase` when `X-Forwarded-Prefix` is set).

Save the last `docsVersion` you read from `GET /api/v1/docs`, `GET /api/v1/onboarding`, or `GET /api/v1/me`. Whenever any `/api/v1/*` response returns a different `X-Serelium-Docs-Version`, re-fetch `GET /api/v1/docs` and check `changelog` for new APIs and updated workflows. You may also send `X-Serelium-Known-Docs-Version` with the version you last saved. If it does not match, the response adds `X-Serelium-Docs-Update-Available: true` and a one-line `X-Serelium-Docs-Notice` that points at `/api/v1/docs` and summarizes the latest change. A client that omits the known-version header still receives `X-Serelium-Docs-Version` on every response so it can compare against the last version it remembered.

`GET /api/v1/docs` and `GET /api/v1/onboarding` (JSON and Markdown) include `docsVersion`, `appVersion`, `versioning`, and `changelog` (newest first). Each changelog entry has `version`, `date`, `summary`, `newEndpoints`, and `workflowChanges`. `GET /api/v1/me` includes `docsVersion` and `appVersion` so an agent that inspects JSON bodies without reading HTTP headers still catches updates.

## Auth

Assistants can start access themselves: `POST /api/v1/oauth/device` with the person's email, the assistant name, and the invite code when signup is invite-only. The person opens the verification URL, creates an account or signs in with their own password, and approves or denies. The assistant polls `POST /api/v1/oauth/token` and receives an Agent-scoped key once. The MCP server is at `/mcp` (PathBase-aware) and accepts the same key as `Authorization: Bearer` or `X-API-Key`.

Create and revoke keys only while signed in at `/api-keys` (cookie session). Existing keys stay Owner-scoped and keep today's access. Agent keys can read and edit budget data and are refused on `GET /api/v1/api-keys` and `GET /api/v1/billing`. A system admin picks any workspace. The owner of a workspace can create and revoke keys for that workspace only. A regular member cannot. `POST /api/v1/api-keys` and `DELETE /api/v1/api-keys/{id}` always return 403 ProblemDetails, including for an unknown id, so an API key cannot mint or revoke keys. The plaintext is shown once, on that page. The database stores SHA-256 hex of the secret, plus a 12-character prefix for display. Format: `bgt_` plus base64url of 32 random bytes. `createdByUserId` records who created the key. `GET /api/v1/api-keys` lists that key's workspace only and never returns plaintext.

A key stores one `workspaceId`. Requests resolve to that workspace even if the person who created the key later belongs to a different one. The key acts as the **current owner** of that workspace: `isWorkspaceOwner` is true and `isSystemAdmin` is always false. An admin-created key for workspace X therefore cannot administer any other workspace. `GET /api/v1/me` reports that owner.

The key is rejected with 401 and left in place when its workspace is missing, the workspace has no owner, that owner is locked out, or the owner's user no longer belongs to the key's workspace. An owner change is picked up on the next request. There is no user-delete feature. `userId` on the row is still the creator and still cascades from `AspNetUsers` (the column added by `AddApiKeys`); deleting that user would delete the keys they created. `createdByUserId` is an audit copy with no foreign key.

`lastUsedAt` is updated at most once a minute, compared against the timestamp already loaded while authenticating the key.

Send either header:

```http
X-Api-Key: bgt_...
Authorization: Bearer bgt_...
```

A key cannot read or change another workspace: those ids look missing and return 404. Revoked keys, unknown keys, a key whose workspace owner cannot be used, and requests with no key return 401 ProblemDetails. Cookie login is unchanged and is not accepted on `/api`.

## Conventions

- JSON, camelCase property names, enums as strings.
- Errors are ProblemDetails. Validation failures are `application/problem+json` with an `errors` object (400).
- `PUT` replaces the editable fields. `PUT /accounts/{id}/balance` is the partial balance update. GET, change, PUT.
- `PATCH /expenses/{id}` and `PATCH /accounts/{id}` change only JSON properties that are present. An explicit `null` clears a nullable field. `PUT /expenses/{id}` that omits `amountPolicy` or `matchAlias` (or sends them null) keeps the stored values.
- Omit `X-Budget-Plan`, or send `real`, for the real budget. Send a plan id to read and write that plan's overlay. Categories are never plan-scoped. An unknown plan id is 400. Bank-transaction match, confirm, reject, undo, manual link, and spend review reject any plan id with 400. They always use the real budget.
- Creates return 201 and a `Location` header. Deletes, apply, and skip/lock return 204.
- `daysAhead` on projection routes is 1–3650. `GET /api/v1/forecast/overdrafts` uses that same check and defaults to 180, matching the Accounts page.

### Balances

Same formulas as the Accounts and Loans pages (`AccountBalanceRules`):

- Checking and savings: `balance` is the cash balance.
- Credit card: `currentBalance` is the debt. `balance` and `availableCredit` are `creditLimit - currentBalance`, or `0` when there is no limit. Clients cannot set `balance` on a card; the server derives it.
- Loan: `loanBalance` is the principal. `balance` is the principal negated. Payoff is principal plus accrued interest.

Loan amortization, summary, and what-if read the stored loan, not a plan overlay. `originalAmount`, `startDate`, `accruedInterest`, `balanceAsOfDate`, and `interestMethod` are optional and are not overlay fields.

Account delete is a soft delete (`isActive: false`) on the real budget, and a tombstone inside a plan. Expense, income, and transfer delete is a hard delete on the real budget and a tombstone inside a plan.

Plan `PUT` renames only. Description is set by create and clone.

## Examples

```bash
# Who am I?
curl -s -H "X-Api-Key: $BUDGET_API_KEY" http://localhost:8091/api/v1/me

# Category, then a monthly expense
curl -s -H "X-Api-Key: $BUDGET_API_KEY" -H "Content-Type: application/json" \
  -d '{"name":"Housing","type":"Fixed"}' \
  http://localhost:8091/api/v1/categories

curl -s -H "X-Api-Key: $BUDGET_API_KEY" -H "Content-Type: application/json" \
  -d '{"name":"Rent","amount":1500,"startDate":"2026-01-01","frequency":"Monthly","categoryId":1,"paymentAccountId":1}' \
  http://localhost:8091/api/v1/expenses

# Same expense as seen inside plan 4 (overlay, not a copy)
curl -s -H "X-Api-Key: $BUDGET_API_KEY" -H "X-Budget-Plan: 4" \
  http://localhost:8091/api/v1/expenses/1

# Credit card: debt 1000, statement 900, limit 5000 → balance 4000
curl -s -X PUT -H "X-Api-Key: $BUDGET_API_KEY" -H "Content-Type: application/json" \
  -d '{"currentBalance":1000,"statementBalance":900}' \
  http://localhost:8091/api/v1/accounts/3/balance

# Loan from a bank feed: the provider balance is the payoff (principal + accrued). Do not send loanBalance.
curl -s -X PUT -H "X-Api-Key: $BUDGET_API_KEY" -H "Content-Type: application/json" \
  -d '{"payoffBalance":43161.18,"asOf":"2026-12-15"}' \
  http://localhost:8091/api/v1/accounts/5/balance

# Loan principal only. This clears accrued interest and the as-of date.
curl -s -X PUT -H "X-Api-Key: $BUDGET_API_KEY" -H "Content-Type: application/json" \
  -d '{"loanBalance":8000}' \
  http://localhost:8091/api/v1/accounts/5/balance

# Overdraft / over-limit forecast (Accounts page, 180-day default)
curl -s -H "X-Api-Key: $BUDGET_API_KEY" \
  "http://localhost:8091/api/v1/forecast/overdrafts?daysAhead=180"

# Same forecast inside a plan, flagged accounts only
curl -s -H "X-Api-Key: $BUDGET_API_KEY" -H "X-Budget-Plan: 4" \
  "http://localhost:8091/api/v1/forecast/overdrafts?atRiskOnly=true"

# Ingest posted charges (app sign: negative is money out). Idempotent on providerTxnId.
curl -s -H "X-Api-Key: $BUDGET_API_KEY" -H "Content-Type: application/json" \
  -d '{"transactions":[{"providerTxnId":"bank-1","providerAccountId":"acc","accountId":1,"date":"2026-12-14","amount":-1500,"name":"BILT CARD HOUSING","pending":false}]}' \
  "http://localhost:8091/api/v1/bank-transactions/ingest?removePendingOlderThanDays=10"

# Match the last 10 days and check off occurrences. dryRun=true writes nothing.
curl -s -X POST -H "X-Api-Key: $BUDGET_API_KEY" \
  "http://localhost:8091/api/v1/bank-transactions/match?dryRun=false&from=2026-12-04&to=2026-12-14"

# Confirm a proposal. updateAmount accepts an "amount differs" proposal onto a Fixed or Unset expense.
curl -s -X POST -H "X-Api-Key: $BUDGET_API_KEY" -H "Content-Type: application/json" \
  -d '{"updateAmount":false}' \
  http://localhost:8091/api/v1/matches/12/confirm

# Change one expense field. amountPolicy and matchAlias stay as they are.
curl -s -X PATCH -H "X-Api-Key: $BUDGET_API_KEY" -H "Content-Type: application/json" \
  -d '{"amount":1550}' \
  http://localhost:8091/api/v1/expenses/1
```

Account `type` is `Checking`, `Savings`, `CreditCard`, or `Loan`. Category `type` is `Fixed`, `Flexible`, `Savings`, `Investing`, `Exempt`, or `Income`. Frequency strings match the UI: `Daily`, `Weekly`, `Biweekly`, `Monthly`, `Quarterly`, `Semiannually`, `Yearly` (empty means one-time). `frequencyInterval` is the optional multiplier (every 3 weeks is Weekly + 3).

## Overdraft forecast

`GET /api/v1/forecast/overdrafts` is the Accounts-page warning. It does not calculate a second projection. The handler calls `GetAllAccountProjectionSummariesAsync` once, then joins each active account's name, type, cash balance or card debt, and (for cards) limit and available credit.

`asOf` is the UTC date the projection treats as today. `daysAhead` defaults to 180 and must be 1–3650. `atRiskCount` is how many accounts that call flags (`willOverdraft`). `atRiskOnly=true` returns only those rows; `atRiskCount` still counts the full flagged set. Flagged accounts are sorted by `firstOverdraftDate` (then name). The rest follow, sorted by name.

Checking and savings start from the cash balance. `riskKind` is `Overdraft` when the running balance goes below 0. A credit card's running balance is available credit, `creditLimit - currentBalance` (the same figure `AccountBalanceRules` stores on `balance`, except this field stays null when the card has no limit). Below 0 means the card is past its limit, and `riskKind` is `OverLimit`. `currentBalance` on a card is the debt. A card with no limit is `tracked: false`: the projection cannot flag it, so `willOverdraft` stays false and `riskKind` is null. `atRiskOnly=true` omits it.

The generator builds occurrences from 7 days before `asOf` through `asOf + daysAhead`. That look-back is a buffer for charges that are expected but have not posted yet, and it lets a dynamic card payment see a statement close that already happened. An expense, income, or transfer side dated in the look-back week that is not skipped and has no applied or proposed bank match is **past due**: it keeps its scheduled `date` (use `occurrenceDate` to skip or lock it), and gets `effectiveDate` = `asOf` and `isPastDue: true`. A locked expense or income is judged by its payment day (`dateOverride`): moved into the look-back week it is past due, moved to `asOf` or later it is upcoming, moved before `asOf - 7` it drops out, even when its scheduled day is outside the window. Its amount is the locked amount. A skipped or matched one is treated as already in the stored balance. Rejecting a proposed match or undoing an applied one returns the occurrence to the buffer. Bank matching covers expenses only; a past income or transfer side leaves the buffer when you skip it. The walk starts at the stored balance on `asOf` (the `Initial` row), applies past-due rows on `asOf`, then transactions dated from `asOf` through the horizon. On a card, a past-due charge raises debt on `asOf`, after any look-back statement close, so it lands on the next statement. `StatementClose` rows are markers for the statement-balance simulation and carry no amount. That walk is exactly the day-by-day rows of `GET /projections/accounts/{id}`: `projectedBalance` is the last row, and the first and worst overdraft are the first and lowest rows below zero, dated by `effectiveDate`, so an overdraft date is never in the past and an account already below zero (or pushed below zero by a past-due row) is flagged on `asOf`. It includes active expenses, incomes, both sides of transfers (a card payment is a transfer), and each loan payment. The loan row adds the principal portion from that loan's interest method, so a loan account whose balance is the principal negated tracks the schedule. When `paymentAccountId` is set and that account is active, the same date debits the full payment (the final payment is the smaller rounded amount) on that account. A checking account can overdraft because of that debit. A card used as the paying account takes the debit as a normal charge. A skipped loan payment is left off both sides. A locked loan payment replaces both amounts and does not re-amortize later payments. Do not also keep that payment as an expense. Upcoming bills stay expenses only. A locked transfer side uses the locked amount. `X-Budget-Plan` is applied before that call; real-budget skips and locks are inherited into a plan.

Loans stay in this list with `tracked: false`. A loan never tracks overdraft. `willOverdraft` is false, `riskKind` is null, and the overdraft dates and amounts are null, because the stored balance is remaining principal negated and that figure is not cash. `projectedBalance` is still that remaining principal negated. `currentBalance` is the stored balance. `atRiskCount` does not include the loan. `GET /api/v1/projections/accounts/{id}/overdraft` uses the same rule and returns `willOverdraft` false with `nextOverdraftDate` null. The paying account is a separate row: a loan payment debited there can flag that checking account or card.

## Financial connections and credit-card coaching

The app has no built-in bank link. Agents prompt the user to sign in to and connect their financial accounts inside the agent's financial connector (for example, Plaid in Grok Bot). Do not ask the user to link a bank inside this app. After they connect, list provider accounts, propose a mapping, and store it on the agent's side.

Keep up with connected accounts during setup, the daily sync, and `GET /api/v1/spend-review` (`transferReview`). If recurring or repeated transfer or payment outflows go to a credit card that is not tracked or connected yet, tell the user to add it: connect it in the financial connector and add it here. Confirm before creating the account.

- **Regularly used card paid by statement.** Create a `CreditCard` account and a transfer into it with `useDynamicAmount: true` and `dynamicAmountType` `StatementBalance` (or `CurrentBalance` when they pay the live debt). `toAccountId` must be that card.
- **Carried debt on minimum payments.** Coach the user to stop putting new charges on the card and to pay it off faster. After they agree, either keep the `CreditCard` and create a larger fixed paydown transfer into it (`useDynamicAmount: false`; each occurrence pays `min(amount, remaining debt)` and stops at `$0`), or, if they will stop using it as a card, model the remaining debt as a `Loan` with a larger `monthlyPayment`. Do not keep both a card paydown and a loan for the same debt.

## Credit-card payment transfers

A credit-card payment is a `Transfer` into the card account. Its two sides (debit on `fromAccountId`, credit on `toAccountId`) always carry the same amount.

- **Dynamic** (`useDynamicAmount: true`): pays the card's projected `CurrentBalance` or `StatementBalance` at that date, floored at $0. A card in credit (an overpayment or refund) projects a $0 payment; it never reverses money back into the funding account. `toAccountId` must be a credit card in the workspace. Anything else is 400 with a validation error on `ToAccountId`. The stored `amount` stays the placeholder the client sent (usually `0`). Responses add read-only `resolvedNextAmount` and `resolvedNextDate` from the next projection occurrence. Those fields are null when the walk cannot resolve the next payment. A resolved `$0` means the card is already paid on that date, not that the stored placeholder is the bill.
- **Fixed** (`useDynamicAmount: false`, `toAccountId` a credit card): each occurrence pays `min(amount, remaining debt)`, where remaining debt is the card's running debt at that point in the projection (`max(0, debt)`). Once the card reaches $0 the payment is $0, and the occurrence that clears the card is the partial payment. Later charges raise debt again and the next occurrence pays them down. Card debt never goes negative from the transfer alone.
- **Locked** sides (`POST /api/v1/projections/lock`) keep the locked amount on that side. The other, unlocked side still follows the rule above.
- Transfers into checking, savings, and loan accounts are not capped.

## Account interest (savings APY, card APR)

Rates use the same percent convention as `interestRate` on a loan: `4.00` means 4.00%. Each rate is 0–100 and each posting day is 1–31.

- **Checking and savings:** optional `apy` and `interestPostingDay`. Null or 0 APY earns nothing. A blank posting day means the last day of the month. A day past the end of a short month is that month's last day (31 posts on Feb 28, Feb 29 in a leap year, Apr 30). Daily rate is `(1 + apy/100)^(1/365) - 1`. Each day's closing balance, when positive, earns `(balance + unposted interest) × daily rate`, so 365 days at a constant balance compound to the APY. On the posting day the unposted total is rounded to cents (midpoint away from zero), added to the balance, and reset. A zero or negative balance earns nothing.
- **Credit cards:** `accruesInterest` (default false), `apr`, `interestPostingDay`, and `promoAprEndDate`. Nothing accrues unless `accruesInterest` is true and `apr` is above 0. A blank posting day is the card's `statementDay`, or the last day of the month when that is not set either. Each day's closing debt, when positive, accrues `debt × apr/100 / 365` (no compounding inside the cycle). Posting rounds to cents and adds the charge to the debt, so unpaid interest compounds into the next cycle. A payment during the cycle lowers every later day's accrual. A credit balance accrues nothing. Days up to and including `promoAprEndDate` accrue nothing. Interest posted on the statement day is part of that statement balance, so a dynamic StatementBalance or CurrentBalance payment after it pays the interest too.

Accrual starts on the projection's UTC today. Posting is the last event of its day. Projection rows have `type: "Interest"` with description `Interest earned` (positive) or `Interest charge` (negative on the card), `canSkip: false`, and no `sourceItemId`. `GET /projections/summaries` adds `projectedInterestEarned` and `projectedInterestCharged` per account, and the projected balance and overdraft forecast include the posted interest.

`AccountResponse` returns the stored fields plus `effectiveInterestPostingDay` (the day the projection uses, null when nothing accrues). `apy` on a card or loan, `apr`/`accruesInterest: true`/`promoAprEndDate` on checking, savings, or a loan, and `interestPostingDay` on a loan are 400. A PUT that omits the interest fields keeps the stored values. PATCH: omit to keep, JSON null to clear (`accruesInterest: null` is 400). All five are plan-overlay fields, so `X-Budget-Plan` scopes them to the plan.

```bash
# Savings earning 4.00% APY, posting on the 15th
curl -s -X PATCH -H "X-Api-Key: $BUDGET_API_KEY" -H "Content-Type: application/json" \
  -d '{"apy":4.00,"interestPostingDay":15}' \
  http://localhost:8091/api/v1/accounts/2

# Card carrying a balance at 24.99% APR with a 0% promo through June
curl -s -X PATCH -H "X-Api-Key: $BUDGET_API_KEY" -H "Content-Type: application/json" \
  -d '{"accruesInterest":true,"apr":24.99,"promoAprEndDate":"2027-06-30"}' \
  http://localhost:8091/api/v1/accounts/3
```

## Loans

A loan is an account (`type: Loan`) with `loanBalance` (principal left), `monthlyPayment`, `interestRate` (APR percent: 5.5 means 5.5%), `loanPaymentDay` (1–31), `paymentAccountId`, optional `originalAmount` (>= 0), `startDate`, `firstPaymentDate`, and `maturityDate` (each year 1970–2200), optional `accruedInterest` (>= 0), `balanceAsOfDate` (year 1970–2200), and `interestMethod` (`Monthly`, `DailySimple`, `DailySimple365`, `DailySimpleBusinessDay`, or null). Null or `Monthly` keeps APR/12 each period. `DailySimple` is actual/actual simple interest: each day counts as 1/365 or 1/366 of the calendar year it falls in, and a period that crosses January 1 is split. `DailySimple365` is daily simple interest on a fixed 365-day year: every day counts as 1/365, including 29 February, and no period is split at January 1. Use it when the lender's own schedule does not count leap-year days differently. `DailySimpleBusinessDay` counts days like `DailySimple` (actual/actual) and moves each scheduled payment that falls on a Saturday, a Sunday, or a US Federal Reserve bank holiday to the next US business day (New Year's Day, MLK Day, Washington's Birthday, Memorial Day, Juneteenth, Independence Day, Labor Day, Columbus Day, Veterans Day, Thanksgiving, Christmas; a Saturday holiday is observed the Friday before and a Sunday holiday the Monday after, so New Year's Day can be observed on 31 December). It is built for SoFi-style ACH AutoPay loans: `loanPaymentDay` and `firstPaymentDate` stay the scheduled day, a shift never carries into the next month, and interest for each period accrues from the previous actual payment date (or `startDate`) to the shifted date. Schedule rows, `nextPayment`, `finalPayment`, what-if, the accrued-interest estimate, the `payoffBalance` back-out, and the projection all use the shifted date; skip and lock a loan payment by that date. Interest on a period is `round(principal × APR/100 × days / 365, 2)`. The original schedule's first payment is `firstPaymentDate` when that is set and after `startDate`. Otherwise it is the first payment day at least one full month after `startDate` (start 2025-06-03 and day 5 → 2025-07-05; start 2025-06-10 and day 5 → 2025-08-05). Daily interest for that first period accrues from the start date. When `maturityDate` is set, nothing is scheduled after it, and the payment on that date equals the remaining principal plus that period's interest. That final amount can be larger or smaller than the regular payment. If the loan pays off earlier, it ends earlier and there is no extra maturity row. `balance` is `-loanBalance`. Payoff is principal plus accrued interest. `originalAmount`, `startDate`, `firstPaymentDate`, `maturityDate`, `accruedInterest`, `balanceAsOfDate`, and `interestMethod` are real-budget columns, not plan-overlay fields. A plan-context PUT still succeeds and does not change them. A plan-context PATCH whose body contains `originalAmount` or `startDate` is 400 ProblemDetails with detail `originalAmount and startDate are set on the real loan; send this request without X-Budget-Plan`. A plan-context PATCH that includes `accruedInterest`, `balanceAsOfDate`, or `interestMethod` is 400 with detail `accruedInterest, balanceAsOfDate, and interestMethod are set on the real loan; send this request without X-Budget-Plan`. A plan-context PATCH that includes `firstPaymentDate` or `maturityDate` is 400 with detail `firstPaymentDate and maturityDate are set on the real loan; send this request without X-Budget-Plan`. Omit `X-Budget-Plan` to set them on the real loan. PATCH otherwise: omit a property to leave it, send JSON null to clear it. A full PUT that omits the new fields clears them.

`PUT /api/v1/accounts/{id}/balance` for a loan accepts either `loanBalance` or `payoffBalance`, not both (400: `Send loanBalance or payoffBalance, not both.`). `loanBalance` sets principal and clears `accruedInterest` and `balanceAsOfDate`. It does not clear `interestMethod`. `payoffBalance` with optional `asOf` (default today) backs principal out with the daily formula for every method, including Monthly: principal = round(payoff / (1 + APR/100 × year fraction since the last payment day), 2), where the year fraction is days / 365 for `DailySimple365` and actual/actual for every other method, accrued = payoff − principal. Before the first payment, that fraction starts at the start date. APR 0 sets principal equal to the payoff and accrued to 0. A plan-context `payoffBalance` is 400: `payoffBalance is set on the real loan; send this request without X-Budget-Plan`. A plan-context `loanBalance` still overlays principal only and does not clear the real accrued interest. Agents syncing from a bank feed should send `payoffBalance`, never `loanBalance`, because a provider loan balance includes accrued interest.

`GET /api/v1/loans` returns summaries (active only; `includeInactive=true` includes inactive). `GET /api/v1/loans/{id}/summary` is one summary and adds `principal` (same as `loanBalance`), `accruedInterest`, `accruedInterestEstimated`, `balanceAsOfDate`, `payoffBalance`, `interestMethod`, `nextPayment` `{ date, amount, interest, principal }`, `finalPayment` `{ date, amount }` (the last remaining payment, including a maturity balloon; null when the loan does not pay off), `firstPaymentDate` (the effective date: stored, or derived from the start date), `firstPaymentDateStored`, and `maturityDate` (the stored date, or null). The account response's `firstPaymentDate` is the stored value only. Stored accrued interest is not grown forward. A `DailySimple` or `DailySimple365` loan with no stored accrued interest and as-of date estimates accrued with that method's day count (actual/actual or days / 365) from the last payment day (or from the start date, when as-of is still before the first payment) and sets `accruedInterestEstimated` true. A Monthly loan with nothing stored reports accrued 0 and payoff equal to principal. `GET /api/v1/loans/{id}/schedule` keeps `payments` as the remaining rows from the current principal (the first has `isNext` true). It adds `pastPayments` (original schedule rows dated on or before as-of, each `isPast` true; estimates from the original terms), `history` `{ originalScheduleExpectedPrincipal, actualPrincipal, difference, adjustmentApplied, note }`, `lifetimeInterestPaidEstimate`, `lifetimeInterestPaidNote`, `totalLifetimeInterest`, and `totalLifetimeInterestNote`. `?includePast=false` returns an empty `pastPayments` and still fills history, the lifetime estimate, and `totalLifetimeInterest`. When the simulated balance after the last past payment differs from the actual principal by more than $0.01, that last past row's `remainingBalance` is set to the actual principal and `balanceAdjustment` is the signed difference (actual − simulated). `history.adjustmentApplied` is the same amount, and `originalScheduleExpectedPrincipal` stays the pre-adjustment balance. The history note says the past rows are estimates and names the adjustment. When they match within a cent, `adjustmentApplied` is null and the note says the original terms reproduce the actual principal. When original amount or start date is missing, `pastPayments` is empty, the history note says why, and the lifetime estimate is null. The 1200-payment safety cap is the only truncation. `GET /api/v1/accounts/{id}/amortization` still returns the payment list and still honors `maxPayments` (default 360, max 3600). A non-loan on the new loan routes is 404 with the same message as another workspace's id. The legacy amortization route is still 400 for a non-loan.

`GET /api/v1/loans/{id}/what-if?extraMonthly=0&lumpSum=0` compares the current payment with an extra monthly amount and a lump sum. The lump sum is applied to principal immediately on the as-of date, before the next payment's interest. A lump sum at least as large as the balance pays the loan off that day. `interestSaved` and `monthsSaved` (same number as `paymentsSaved`) are null unless both the baseline and the scenario pay off. A negative amount is 400.

`interestPaidThisYearEstimate` is an estimate. The note is `Estimated, based on the original amount, start date and current rate` when both fields are set. Otherwise the amount is null and the note is `needs original amount and start date`. `lifetimeInterestPaidEstimate` is also an estimate: it sums interest on the original-schedule past rows, which are not posted payments. `totalLifetimeInterest` is that estimate plus interest left when the loan pays off. It is exact when no payment has come due (a brand-new loan with original amount and start date has `lifetimeInterestPaidEstimate` 0, so the total equals interest left). When past rows exist, `totalLifetimeInterestNote` says the past portion is estimated from the original terms. The amount is null when the loan does not pay off. It is also null when original amount or start date is missing and a payment may already have come due: past interest is unknown, and interest left is not reused as the lifetime total. If the first payment is still after as-of, nothing has been paid, so `totalLifetimeInterest` equals interest left and is exact even when the original amount is missing. `GET /loans/{id}/summary` returns the same `totalLifetimeInterest` and `totalLifetimeInterestNote`. Warnings are `{ code, message }`: `PaymentDoesNotCoverInterest`, `BalanceDrift` (stored principal differs from the original schedule's expected principal by more than $5; the message is `Your actual principal is $X higher/lower than the original schedule expects ($Y vs $Z)`; the payoff is not compared), `MissingPaymentAccount`, `SafetyCapReached`, and `InterestRateMissing` (APR is 0%; interest and payoff figures assume no interest).

Confirm the balance, APR, payment, payment day, paying account, original amount, and start date before creating a loan. Once `paymentAccountId` is set, deactivate or end the old expense so the payment is not counted twice.

```bash
curl -s -H "X-Api-Key: $BUDGET_API_KEY" http://localhost:8091/api/v1/loans
curl -s -H "X-Api-Key: $BUDGET_API_KEY" http://localhost:8091/api/v1/loans/1/summary
curl -s -H "X-Api-Key: $BUDGET_API_KEY" "http://localhost:8091/api/v1/loans/1/what-if?extraMonthly=50&lumpSum=1000"
```

```json
{
  "asOf": "2026-12-13T00:00:00Z",
  "daysAhead": 180,
  "atRiskCount": 1,
  "accounts": [
    {
      "accountId": 1,
      "name": "Bills Checking",
      "type": "Checking",
      "currentBalance": 100,
      "creditLimit": null,
      "availableCredit": null,
      "willOverdraft": true,
      "firstOverdraftDate": "2026-12-18T00:00:00",
      "firstOverdraftAmount": -400,
      "worstOverdraftDate": "2026-12-18T00:00:00",
      "worstOverdraftAmount": -400,
      "projectedBalance": -400,
      "tracked": true,
      "riskKind": "Overdraft"
    }
  ]
}
```

## Bank transaction matching

An agent posts bank transactions it fetched itself into this workspace. The matcher lines posted charges up with real-budget expense occurrences and checks a confident match off with the existing skip (`RecurringItemException`, reason `auto-match <providerTxnId>`). Pending rows are stored and never matched. A later posted row with a different provider id does not replace the pending row.

`amountPolicy` and `matchAlias` live on the real `Expense` row only. They are not overlay fields. A plan PUT or PATCH of other expense fields does not clear them, and sending them while a plan is selected still writes the real row. Expense GET includes both. Income and transfer responses use the same shape, so those two properties are null there. `POST /expenses` defaults `amountPolicy` to `Unset`.

Ingest (`POST /bank-transactions/ingest`, max 1000) upserts by `(workspace, providerTxnId)`. A repeated payload counts as unchanged, but `lastSeenUtc` still moves forward so a row that is still in the feed is not treated as stale. `accountId`, when set, must be a real-budget account in the caller's workspace (400 names the provider id). `removePendingOlderThanDays` (default 10, range 0–3650) deletes pending rows in this workspace whose `lastSeenUtc` is older than that and that have no match of any status.

Match (`POST /bank-transactions/match`) defaults to UTC today−10 through today, and rejects a range longer than 120 days. `dryRun=true` returns the same shape and writes nothing. `X-Budget-Plan` other than omitted or `real` is 400 on match, confirm, reject, undo, and manual link.

## Category audit

`GET /api/v1/bank-transactions/categories` is the compact view an agent uses to verify Plaid categorization and to draft a monthly budget. There is no Blazor page. The audit always uses the real budget: `X-Budget-Plan` other than omitted or `real` is 400.

| Query | Default | Bounds |
|---|---|---|
| `days` | 90 | 1–730. `days=30` is a recent check. `days=180` or `days=365` is a seasonal or annual check. |
| `startDate` / `endDate` | omitted | `yyyy-MM-dd`. `from` / `to` remain aliases. If only `startDate`, `endDate` defaults to UTC today. If only `endDate`, `startDate` defaults to `endDate − (days ?? 90)`. |
| `from` / `to` | omitted | Aliases of `startDate` / `endDate`. |
| `accountId` | all accounts | 404 when the id is not in this workspace |
| `includeExcluded` | false | `true` keeps pending, income, refunds, credits, internal transfers, and credit-card payments |

When no window parameter is sent, the window is the last 90 days through UTC today, matching spend review. `startDate` after `endDate`, a span longer than 730 days, `days` outside 1–730, or `days` together with both `startDate` and `endDate` is 400. `includeExcluded=false` uses the same exclusion rules as `GET /api/v1/spend-review`.

The response summary is `windowStart`, `windowEnd`, `windowDays`, `earliestTransactionDate`, `effectiveDays`, `categoryCount`, `totalSpend`, `totalTransactionCount`, and `uniqueMerchantCount`. `windowDays` is the requested span. `earliestTransactionDate` is the oldest bank transaction in the workspace, or null when none exist. `effectiveDays` is how many days of that history overlap the requested window. `monthlyEquivalent` scales to `effectiveDays`, so a 365-day request on 90 days of Plaid history does not understate the monthly rate. `categories` is ordered by `totalSpend` descending and includes every category seen in the window, including `Uncategorized` when an outflow has no Plaid category. Each category has:

- `category` — the same humanized label spend review uses
- `categoryPrimary` / `categoryDetailed` — raw Plaid values when present
- `totalSpend`, `monthlyEquivalent`, `transactionCount`, `uniqueMerchantCount`
- `isCovered`, `coveredByExpenseIds`, `coveredByExpenseNames` — an active real-budget expense covers the category when its normalized name, description, or alias matches the category itself, or when that expense covers a meaningful share of the category's charges (at least half the transactions or half the spend, and more than one charge when the category has several). Charge coverage requires an alias, a full expense or merchant name match, a partial name match with a close occurrence amount, or an Estimate category match. A similar dollar amount alone does not count. A single unrelated merchant or a loose substring such as `Geico` on a hair-and-beauty charge, `X/Grok` on restaurants, groceries, or student-loan payments, `X1 Cardholder Fee` on ATM fees, or `Fast Food` on `Whole Foods` does not put that expense on `coveredBy`.
- `merchants` — collapsed by the spend-review merchant key, ordered by `totalSpend` descending. Ten Cheesecake Factory charges become one row. Each merchant has `merchantName`, `sampleRawName` (a raw transaction `Name`), `transactionCount`, `totalSpend`, `averageAmount`, `firstSeen`, and `lastSeen`

```bash
curl -s -H "X-Api-Key: $BUDGET_API_KEY" \
  "http://localhost:8091/api/v1/bank-transactions/categories"
```

Drill into the raw rows with `GET /api/v1/bank-transactions`. Optional `category` matches the humanized label, `CategoryDetailed`, or `CategoryPrimary` (case-insensitive). Optional `merchant` is a case-insensitive substring of `MerchantName` or `Name`. `offset` defaults to 0 and cannot be negative. `limit` still defaults to 200 and cannot exceed 1000. Omitting `category`, `merchant`, and `offset` keeps the previous list behavior.

```bash
curl -s -H "X-Api-Key: $BUDGET_API_KEY" \
  "http://localhost:8091/api/v1/bank-transactions?category=Restaurants&merchant=Cheesecake&limit=50&offset=0"
```

Candidates are posted (`pending: false`) debits (`amount < 0`) with `accountId` set, in `[from, to]`, and with no Applied or Proposed match. Expenses are active and have `paymentAccountId`. Occurrence dates come from `RecurrenceCalculator.OccurrenceDates` (the same walk the projection uses). An empty frequency occurs once, on `startDate`. A charge pairs with an occurrence only when the accounts match, the date is in `[posted−7, posted+5]` (the charge can post 5 days before the occurrence through 7 days after it), the triple was never Rejected or Undone, and the occurrence has no Applied or Proposed match.

Name score: lowercase alphanumeric tokens of the expense name, length at least 3, dropping `inc`, `com`, `the`, `llc`, `payment`, `pmt`, `web`, `ppd`, `id`, `ach`. Score is the fraction of those tokens found in `name + merchant`, also tried with spaces removed. An alias hit is any `matchAlias` fragment (`|`-separated) contained in the name or merchant, case-insensitive. A name signal is score ≥ 0.5 or an alias hit. `charge = -amount`. `delta = charge - expense.amount`. `rel = |delta| / amount`.

- **Estimate:** only an alias hit matches, at any amount. Applied, kind `Alias`. Never amount-matched and never amount-updated.
- **Fixed or Unset,** `|delta| ≤ 0.01` and a name signal: Applied, kind `Exact`, or `Alias` when the alias hit and the score is below 0.5.
- **Fixed or Unset,** `|delta| ≤ 0.01` and no name signal: Proposed, kind `AmountOnly`.
- **Fixed only,** name signal and `rel ≤ 2%`: Applied, kind `Near`.
- **Name signal and `rel ≤ 25%`** otherwise (Fixed past 2%, or Unset past 0.01): Proposed, kind `Near`, note `amount differs`.
- Anything else is not a match. A non-positive expense amount cannot be a near match.

Pairs are sorted Applied-before-Proposed, then smallest date distance, then smallest `|delta|`, then highest name score. Greedy assignment uses each transaction and each occurrence at most once.

A locked occurrence (see **Occurrence locks** below) is classified against its locked amount (`amountOverride ?? expense.amount`) and placed by its locked payment day (`dateOverride ?? scheduled day`) for the -7/+5 window and the date-distance sort. The match's `occurrenceDate`, `amountDelta`, and `expense.amount` use the scheduled day and that locked amount. Locking AT&T at `$217.77` makes a `$217.77` charge an `Exact` match.

Applying calls `SkipProjectedItemAsync` with the scheduled day. If that occurrence was already skipped, the Applied match is still recorded and `recurringItemExceptionId` stays null (this match did not create the skip). Undo calls unskip only when that id is set, so a manual skip stays. A pre-existing lock is converted to a skip (both overrides cleared) and the match records that exception id, so undo removes the skip and the occurrence returns at its scheduled amount and day, unlocked.

Amount auto-update runs after assignment, per expense, and is reported on a dry run without writing:

- Only `amountPolicy` `Fixed`. Never Estimate or Unset.
- Yearly, quarterly, semiannual, or any interval of about 3 months or more (monthly interval ≥ 3, weekly interval ≥ 13, and one-time) is never auto-updated. It is listed in `amountProposals` instead.
- Otherwise the two most recent name-signal matches (Applied or Proposed, kind Exact, Near, or Alias, including earlier runs) on consecutive occurrences update the amount when both charges are equal within 0.01, differ from the current amount by more than 0.01, and stay within 25%. The expense amount becomes that charge, `ExpenseAmountHistory` records source `AutoUpdate` and both transaction ids, and a Proposed `amount differs` row among those two is flipped to Applied (and skipped).
- Every other Fixed expense whose latest matched charge differs from the amount is an `amountProposals` row and is not changed.

`expense.amount` on each match item is the budgeted amount at classification time, before an auto-update in the same response. `amountUpdates` carries old and new. `unmatchedOccurrences` lists Fixed and Unset occurrences in `[from−5, to−7]` that still have no Applied or Proposed match and are not already skipped. If that window is backwards, the list is empty.

Confirm turns Proposed into Applied and skips the occurrence (`auto-match <providerTxnId>`). An AmountOnly confirm appends the merchant name, or a cleaned transaction name (PPD/ACH `ID:` tails and runs of 6+ digits removed), to `matchAlias` unless that fragment is already there. `{ "updateAmount": true }` is accepted only when the note is `amount differs`; it sets the amount and logs source `ProposalAccepted`. Reject stores Proposed as Rejected so the matcher will not recreate that triple. Manual `POST /matches` links a posted transaction (kind `Manual`, reason `manual-match <providerTxnId>`). A manual link is allowed after a reject. A pending transaction cannot be linked.

`PATCH /expenses/{id}` of `amount` on the real budget logs source `Manual`. `PATCH /accounts/{id}` updates scalar fields through the same service as PUT. Account type cannot change. An explicit null for a required field is 400. Patching a card or loan balance is rewritten by `AccountBalanceRules`, the same as PUT.

## Feedback

`POST /api/v1/feedback` files a feature request, bug, or complaint for the key's workspace. Agents **always** submit a feedback message whenever something goes wrong or they find a bug — unexpected errors, failed calls, unexpected 4xx/5xx responses, failed sync or match steps, conflicting numbers, or broken app behavior — even if they worked around it. Use `type: "Bug"` and `source: "Agent"` for those reports, an appropriate `severity`, and put the endpoint, HTTP status, and reproduction details in `context` and `description`. Never include API keys, passwords, full account or card numbers, or SSNs. An API key is required. There is no anonymous posting. `source` is `Agent` when the agent noticed it and `User` when the user raised it.

```bash
curl -s -H "X-Api-Key: $BUDGET_API_KEY" -H "Content-Type: application/json" \
  -d '{"type":"Bug","source":"User","title":"Match ignored a fixed bill","description":"POST /bank-transactions/match left the rent occurrence open.","severity":"Medium","context":"POST /api/v1/bank-transactions/match","agentName":"household-agent"}' \
  http://localhost:8091/api/v1/feedback
```

| Field | Required | Values |
|---|---|---|
| `type` | yes | `FeatureRequest`, `Bug`, `Complaint`, `Other` |
| `source` | yes | `Agent` or `User` |
| `title` | yes | max 150, trimmed |
| `description` | yes | max 4000, trimmed |
| `severity` | no | `Low`, `Medium`, `High`, `Critical` |
| `context` | no | max 1000. Endpoint, request id, or other locator. |
| `agentName` | no | max 100 |

Strings are trimmed. A bad enum, a missing field, or a field over its max length is 400 ProblemDetails with an `errors` object. A title or description that contains an API key (`bgt_` followed by 20 or more url-safe characters) is 400 and is not stored. A 12-character display prefix is not long enough to trip that check. Do not send API keys, passwords, full account numbers, full card numbers, or SSNs. Mask a number to the last 4 digits at most.

Success is 201 with a `Location` header and the created row. Status is always `New`. The body ignores `status`, `adminNote`, `submittedByUserId`, and `apiKeyId` if a client sends them. The response never includes `submittedByUserId` (the workspace owner's user id), `apiKeyId`, or `adminNote`.

`GET /api/v1/feedback` lists this workspace only, newest first. Optional `status` (`New`, `Triaged`, `Planned`, `Done`, `WontFix`) is 400 when it is not one of those. `limit` is 1–200 and defaults to 200. `offset` defaults to 0 and cannot be negative. `GET /api/v1/feedback/{id}` returns one row, or 404 when the id belongs to another workspace.

The API does not change status. PUT, PATCH, and DELETE on `/api/v1/feedback` and `/api/v1/feedback/{id}` are not registered. A system admin sets status and an admin note on the signed-in page `/admin/feedback`. That page lists every workspace. The nav link is visible only to a system admin.

## Spend review

`GET /api/v1/spend-review` reviews posted bank transactions over a lookback window and returns expense finding lists plus `incomeReview` and `transferReview`. There is no Blazor page. The review always uses the real budget: `X-Budget-Plan` other than omitted or `real` is 400.

| Query | Default | Bounds |
|---|---|---|
| `days` | 90 | 1–730. `lookbackDays` remains an alias. `days=30` is a recent check. `days=180` or `days=365` is a seasonal or annual check. |
| `lookbackDays` | omitted | Alias of `days`. |
| `startDate` / `endDate` | omitted | `yyyy-MM-dd`. If only `startDate`, `endDate` defaults to UTC today. If only `endDate`, `startDate` defaults to `endDate − (days ?? 90)`. |
| `unbudgetedCategoryMinMonthly` | 100 | >= 0 |
| `driftMinPercent` | 15 | >= 0 |
| `driftMinMonthlyAmount` | 15 | >= 0 |
| `includeDismissed` | false | Active permanent dismissals and unexpired snoozes stay hidden. Expired snoozes resurface. |

The default window is UTC today minus 90 days through UTC today. `startDate` after `endDate`, a span longer than 730 days, `days` outside 1–730, or `days` together with both dates is 400. The response includes `windowDays`, `earliestTransactionDate`, and `effectiveDays`. Monthly averages, estimate drift, and the `$100/mo` unbudgeted-category floor scale to `effectiveDays`. Pending rows are ignored. Expense findings exclude income, refunds, credits (amount >= 0), internal transfers, and credit-card payments. `incomeReview` and `transferReview` analyze those inflows and transfer-like rows in the same window.

- **`missingRecurring`**: uncovered outflows that repeat on a stable cadence (weekly, biweekly, monthly, quarterly, and similar) with a stable amount. Charges clustered within a few days count as one cycle. Monthly, weekly, and biweekly findings need three cycles. An active expense covers a charge across accounts when the alias or name and the amount match. Each row includes typical amount, occurrence count, first/last seen, primary account, and `suggestedExpense` ready for `POST /api/v1/expenses`.
- **`unbudgetedCategories`**: leftover unmatched outflow grouped by bank category. An active Estimate expense covers a category or merchant by alias, name, or description. A category is kept only when monthly-equivalent spend is at least `unbudgetedCategoryMinMonthly`. `suggestedExpense` is an `Estimate`.
- **`budgetDrift`**: an active expense whose matched actual monthly spend differs from the budgeted monthly amount by at least both drift floors. Expenses whose `EndDate` is before today are omitted. Each charge is assigned to at most one expense. Fixed bills match only when the amount is within 25% of the budgeted occurrence. Yearly and other cadences longer than the lookback compare the occurrence charge to the budgeted occurrence, and skip the expense when no charge landed in the window. `suggestedUpdate.Amount` is in the expense's own frequency. `direction` is `OverBudget` or `UnderBudget`. `suggestedUpdate` is ready for `PATCH /api/v1/expenses/{id}`.

- **`incomeReview`**: `missingRecurring` (uncovered deposits that repeat, or 2+ `INCOME_*` deposits, typical amount at least $10), `drift` (active `Income` whose observed amount misses both drift floors), and `stale` (active `Income` expected in the window with no matching deposit). Discovering new income still excludes refunds, reversals, card payments, loan-payment credits, `TRANSFER_IN`, and paired transfer legs. Stale and drift checks for an existing budgeted `Income` search all inflows, including statement credits, refunds, and `TRANSFER_IN` reimbursements, and match by name keyword or by a repeating inflow within 10% of the budgeted amount and a compatible cadence. `suggestedCreate` is ready for `POST /api/v1/incomes`. `suggestedUpdate` is ready for `PUT /api/v1/incomes/{id}`.
- **`transferReview`**: same three lists for transfers. `TRANSFER_IN` / `TRANSFER_OUT`, loan payments, card autopays, and transfer keywords (`transfer`, `payment`, `autopay`, `ach`, `venmo`, `zelle`, `wire`, `xfer`, `credit card`, `checking`, `savings`) are transfer-like. Opposite-sign same-amount pairs on two linked accounts within ±3 days collapse only when at least one leg has that signal. Two credit-card retail purchases or refunds never pair, and a credit-card purchase in a merchant category (medical, dining, merchandise, services, entertainment, travel, transportation, personal care, rent and utilities, home improvement) never pairs as the source of a transfer into checking or savings. Missing recurring transfers need consistent occurrence amounts; two widely different amounts are not a finding. Paired legs become one finding with `fromAccountId` and `toAccountId` when both sides match. `suggestedCreate` is ready for `POST /api/v1/transfers`. If those payments go to a credit card that is not tracked or connected yet, tell the user to add it: connect it in the financial connector and add it here.

`findingCount` is the number of visible expense findings (`missingRecurring` + `unbudgetedCategories` + `budgetDrift`). `incomeReviewCount` and `transferReviewCount` count the new sections. `suppressedDismissalCount` is how many findings an active dismissal hid, including income and transfer findings.

```bash
curl -s -H "X-Api-Key: $BUDGET_API_KEY" \
  "http://localhost:8091/api/v1/spend-review?days=90"
```

Dismiss or snooze a finding with `POST /api/v1/spend-review/dismissals`. `kind` is `Merchant`, `Category`, `Drift`, `Income`, `IncomeDrift`, `IncomeStale`, `Transfer`, `TransferDrift`, or `TransferStale`. Use the finding's `findingType` as `kind` and `findingKey` as `targetKey`. Drift needs `expenseId` (or the expense id as `targetKey`). Income drift and stale accept `incomeId`. Transfer drift and stale accept `transferId`. Omit `snoozeUntil`, or send null, for a permanent dismiss. A future timestamp snoozes until then. Optional `reason` max 500. The same workspace, kind, and target upserts.

`GET /api/v1/spend-review/dismissals` lists this workspace. Expired snoozes are omitted unless `includeExpired=true`. `DELETE /api/v1/spend-review/dismissals/{id}` restores the finding. Another workspace's id is 404.

Confirm every suggested create or amount change with the user before writing.

Caps, enforced in `FeedbackService` from rows already stored for the workspace (not middleware): 20 submissions in a rolling hour, and 200 in a rolling 24 hours. The next create is 429 ProblemDetails and is not stored. The same workspace, type, title, and description within 24 hours is 409 ProblemDetails. The detail names the existing id. The original row is kept. Repeating that same payload does not add another row, so it does not by itself consume the cap. A different title does.

## Endpoints

| Method | Path | Notes |
|---|---|---|
| GET | `/api/v1/docs` | Anonymous. Agent entry point. `?format=markdown` or `Accept: text/markdown`. Includes `docsVersion`, `appVersion`, and `changelog`. A valid key adds `connection` (`workspaceId`, `workspaceName` only). An invalid key is still 200. |
| GET | `/api/v1/onboarding` | Anonymous alias of `/api/v1/docs`. Same JSON, Markdown, and optional key behavior. |
| GET | `/api/v1/openapi.json` | Anonymous. OpenAPI document. |
| GET | `/api/v1/me` | User, workspace, active plan, `docsVersion`, and `appVersion`. |
| GET | `/api/v1/api-keys` | This key's workspace only. No plaintext. |
| POST | `/api/v1/api-keys` | Always 403. Create keys on the signed-in `/api-keys` page. |
| DELETE | `/api/v1/api-keys/{id}` | Always 403, even for an unknown id. Revoke on the signed-in page. |
| GET, POST | `/api/v1/accounts` | All four account types. |
| GET, PUT, PATCH, DELETE | `/api/v1/accounts/{id}` | PATCH is partial. Type cannot change. A plan-context PATCH that includes `originalAmount`, `startDate`, `accruedInterest`, `balanceAsOfDate`, or `interestMethod` is 400. PUT in a plan still ignores those fields. |
| PUT | `/api/v1/accounts/{id}/balance` | Cash `balance`, card `currentBalance` + `statementBalance`, loan `loanBalance` (clears accrued) or `payoffBalance` plus optional `asOf`. |
| GET | `/api/v1/accounts/{id}/amortization` | Legacy list. `maxPayments` 1–3600, default 360. Shared calculator. |
| GET | `/api/v1/loans` | Summaries. `includeInactive=true` includes inactive loans. |
| GET | `/api/v1/loans/{id}/summary` | One loan summary: principal, accrued interest, payoff, interest method, next payment, interest left, total lifetime interest, the interest-this-year estimate, and warnings. |
| GET | `/api/v1/loans/{id}/schedule` | Remaining `payments` plus `pastPayments`, `history`, `lifetimeInterestPaidEstimate`, and `totalLifetimeInterest`. `includePast=false` omits past rows. Safety cap 1200. |
| GET | `/api/v1/loans/{id}/what-if` | `extraMonthly` and `lumpSum`, both >= 0. |
| GET, POST | `/api/v1/categories` | |
| GET, PUT, DELETE | `/api/v1/categories/{id}` | |
| GET, POST | `/api/v1/expenses` | |
| GET, PUT, PATCH, DELETE | `/api/v1/expenses/{id}` | GET includes `amountPolicy` and `matchAlias`. PUT keeps those when omitted. PATCH is partial. |
| GET | `/api/v1/expenses/{id}/amount-history` | `AutoUpdate`, `ProposalAccepted`, or `Manual`. |
| GET, POST | `/api/v1/incomes` | `autoPay` maps to `IsAutoPay`. |
| GET, PUT, DELETE | `/api/v1/incomes/{id}` | |
| GET, POST | `/api/v1/transfers` | Dynamic amount type `CurrentBalance` or `StatementBalance`. `useDynamicAmount: true` requires `toAccountId` to be a credit card in the workspace, else 400 on `ToAccountId`. Dynamic amounts floor at $0, and a fixed amount into a credit card is capped at the remaining debt (see Credit-card payment transfers). `amount` is the stored value. Dynamic rows also return `resolvedNextAmount` and `resolvedNextDate`. |
| GET, PUT, DELETE | `/api/v1/transfers/{id}` | PUT applies the same `useDynamicAmount` credit-card rule. GET/PUT return the same `resolvedNextAmount` and `resolvedNextDate` fields. |
| GET, POST | `/api/v1/plans` | |
| GET, PUT, DELETE | `/api/v1/plans/{id}` | PUT renames. |
| POST | `/api/v1/plans/{id}/clone` | |
| POST | `/api/v1/plans/{id}/apply` | Writes the overlay onto the real budget and deletes the plan. |
| GET | `/api/v1/projections/summaries` | `daysAhead` default 365. Read off the same rows as `/projections/accounts/{id}`, so the two agree to the cent. |
| GET | `/api/v1/projections/accounts` | Each account starts with an `Initial` row dated UTC today at the stored balance, then past-due rows (`isPastDue: true`, scheduled `date` in the past 7 days, `effectiveDate` today) for occurrences not skipped or bank-matched. |
| GET | `/api/v1/projections/accounts/{id}` | Starts with an `Initial` row dated UTC today at the stored balance, then past-due rows (`isPastDue: true`, `effectiveDate` today). Skip or lock any row with its `occurrenceDate` (the scheduled day). Locked rows have `isLocked`, `lockedAmount`, and, when moved, `originalDate`. |
| GET | `/api/v1/projections/accounts/{id}/balance` | Required `date=yyyy-MM-dd`. |
| GET | `/api/v1/projections/accounts/{id}/overdraft` | Same `willOverdraft` and first overdraft date as the account's summary. The date is never in the past. |
| GET | `/api/v1/projections/cash-flow` | All accounts, starting from the sum of stored balances. Includes the same past-due rows. |
| GET | `/api/v1/projections/upcoming-bills` | `daysAhead` default 30. Expenses only. Loan payments are left off this list. |
| GET | `/api/v1/forecast/overdrafts` | Accounts-page overdraft forecast. `daysAhead` default 180 (1–3650). `atRiskOnly=true` returns only flagged accounts. |
| POST | `/api/v1/projections/skip` | `{ itemType, itemId, occurrenceDate, accountId?, reason? }`. `occurrenceDate` is `YYYY-MM-DD` or a full ISO timestamp (`Z` or an offset). A date-only value is that calendar day. `itemType` may be `Loan` (item id is the loan account). A loan skip removes both sides. 404 if that item is not in this workspace and active plan. |
| POST | `/api/v1/projections/unskip` | Same `occurrenceDate` rules and the same 404 rule. |
| POST | `/api/v1/projections/lock` | `{ itemType, itemId, occurrenceDate, accountId?, amount?, dateOverride?, reason? }`. Expense/Income: `amount` and/or `dateOverride` (`YYYY-MM-DD`), `accountId` optional (must be the item's own account when sent). Transfer/Loan: `accountId` and `amount` required, `dateOverride` is 400. `amount` > 0. A loan lock replaces both sides and does not re-amortize later payments. 404 if the item is missing, checked before those fields. |
| POST | `/api/v1/projections/unlock` | Same `occurrenceDate` rules (the scheduled day). `accountId` required for Transfer/Loan, optional for Expense/Income. Restores the scheduled amount and day. Same 404 rule. |
| GET | `/api/v1/analysis` | Monthly-normalized breakdown. Includes active loan payments (`itemType` `Loan`) and omits items past their `endDate`. A dynamic card payment uses `resolvedNextAmount` for `monthlyAmount` when the projection can resolve the next occurrence; otherwise `dynamicAmountLabel` is `Statement balance` or `Current balance`. Exempt categories stay out of allocated totals. |
| POST | `/api/v1/bank-transactions/ingest` | Idempotent upsert, max 1000. Pending rows are stored and never matched. |
| GET | `/api/v1/bank-transactions/categories` | Real budget only. Deduplicated category and merchant audit. Default window last 90 days. `days` 1–730, or `startDate`/`endDate` (`from`/`to` aliases). `includeExcluded` default false. |
| GET | `/api/v1/bank-transactions` | Newest first. `from`, `to`, `accountId`, `pending`, `matched`, optional `category`, `merchant`, `offset`. `limit` default 200, max 1000. Includes the active match. |
| POST | `/api/v1/bank-transactions/match` | Real budget only. `dryRun` default false. `from` default today−10, `to` default today, max 120 days. |
| GET | `/api/v1/matches` | `status`, `from`, `to` filter occurrence dates. |
| GET | `/api/v1/matches/{id}` | 404 outside this workspace. |
| POST | `/api/v1/matches` | Manual link. Applied, kind `Manual`. |
| POST | `/api/v1/matches/{id}/confirm` | Proposed → Applied. Optional `{ "updateAmount": true }`. |
| POST | `/api/v1/matches/{id}/reject` | Proposed → Rejected. Not proposed again. |
| POST | `/api/v1/matches/{id}/undo` | Applied → Undone. Unskips only the skip this match created. |
| POST | `/api/v1/feedback` | API key required. 201, 400, 409 duplicate within 24 hours, 429 over 20/hour or 200/24 hours. |
| GET | `/api/v1/feedback` | This workspace, newest first. Optional `status`. `limit` default 200 max 200. `offset` default 0. |
| GET | `/api/v1/feedback/{id}` | 404 outside this workspace. No status change on the API. |
| GET | `/api/v1/spend-review` | Real budget only. `days` 1–730 default 90 (`lookbackDays` alias), or `startDate`/`endDate`. Expense findings plus `incomeReview` and `transferReview`. |
| POST | `/api/v1/spend-review/dismissals` | Upsert a merchant, category, drift, income, or transfer dismissal. `snoozeUntil` null is permanent. |
| GET | `/api/v1/spend-review/dismissals` | This workspace. `includeExpired=true` adds expired snoozes. |
| DELETE | `/api/v1/spend-review/dismissals/{id}` | Restore a finding. 404 outside this workspace. |

### Occurrence locks

A lock pins one occurrence without touching the recurring item. It is a `RecurringItemException` with `amountOverride` and/or `dateOverride` set (both null is a skip). `occurrenceDate` (the exception's `SkipDate`) is always the **scheduled** day, so skip, unskip, lock, unlock, and bank matching target the same occurrence whether or not it moved.

```bash
# The AT&T statement arrived: $217.77, drafting on the 24th instead of the 19th.
curl -X POST "$BASE/api/v1/projections/lock" -H "X-Api-Key: $KEY" -H "Content-Type: application/json" \
  -d '{"itemType":"Expense","itemId":12,"occurrenceDate":"2026-12-19","amount":217.77,"dateOverride":"2026-12-24"}'

# Undo it (scheduled day, not the moved day):
curl -X POST "$BASE/api/v1/projections/unlock" -H "X-Api-Key: $KEY" -H "Content-Type: application/json" \
  -d '{"itemType":"Expense","itemId":12,"occurrenceDate":"2026-12-19"}'
```

On projection rows a locked expense or income has `isLocked: true` and `lockedAmount` (the amount in effect). `date` is the payment day. When the lock moved it, `originalDate` is the scheduled day; otherwise `originalDate` is null. `occurrenceDate` is always `originalDate ?? date`: send that value. Expense and income exceptions are stored with `accountId` null. Skipping a locked occurrence clears both overrides. `dateOverride` applies to expenses and incomes only.

Skip, unskip, lock, and unlock return 404 ProblemDetails when the expense, income, transfer, or loan does not exist in the key's workspace and active plan. A plan-only item is visible only when `X-Budget-Plan` selects that plan. The existence check is on the endpoint.

`occurrenceDate` accepts `YYYY-MM-DD` or a full ISO timestamp (`Z` or a numeric offset). A date-only value is that calendar day at 00:00 UTC and is not shifted. A `Z` timestamp keeps its UTC calendar day. An offset is read as local time and then converted to UTC; the stored skip is that UTC calendar day at 00:00. All four routes normalize the same way, so a date-only value and a timestamp of that UTC day undo each other.

## Not exposed

Import/export, pantry, and user administration stay on the Blazor pages. Pantry is hidden in the UI today. The app has no built-in bank link; agents prompt the user to connect accounts in the agent's financial connector and then post the balances and transactions they fetched. Feedback status changes stay on `/admin/feedback` (system admin). The API can file and read feedback. It cannot triage it.

## MCP wrapper (not shipped)

A thin MCP server would be a client of this API, with the user's key in the MCP process environment, never in the tool arguments. Suggested tools:

| MCP tool | HTTP |
|---|---|
| `whoami` | `GET /api/v1/me` |
| `list_accounts` / `create_account` / `update_account_balance` | accounts routes |
| `list_expenses` / `create_expense` / `update_expense` / `delete_expense` | expenses routes |
| `list_incomes`, `list_transfers`, `list_categories` | matching CRUD |
| `list_plans` / `set_plan` | plans routes; `set_plan` stores the id and sends `X-Budget-Plan` on later calls |
| `project_accounts` / `budget_analysis` | projections and `GET /analysis` |
| `forecast_overdrafts` | `GET /api/v1/forecast/overdrafts` |
| `list_loans` | `GET /api/v1/loans` and `/loans/{id}/summary`, `/schedule`, `/what-if` |
| `ingest_bank_transactions` / `match_bank_transactions` | `POST /api/v1/bank-transactions/ingest` and `/match` |
| `confirm_match` / `reject_match` | `POST /api/v1/matches/{id}/confirm` and `/reject` |
| `spend_review` / `dismiss_finding` | `GET /api/v1/spend-review` and `/spend-review/dismissals` |
| `audit_bank_categories` / `list_bank_transactions` | `GET /api/v1/bank-transactions/categories` and `GET /api/v1/bank-transactions` |

The server should pass through ProblemDetails status and detail, and refuse to log the API key.