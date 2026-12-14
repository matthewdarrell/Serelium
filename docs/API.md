# Budget API (v1)

JSON API for an agent that holds a user's API key. It calls the same Application services as the Blazor UI, so workspace filters, plan overlays, and balance rules match the pages.

Base path: `/api/v1`. Behind the public site the prefix is `/budget`, so the URL is `https://athenity.ddns.net/budget/api/v1/...`. On the LAN there is no prefix: `http://budget.local/api/v1/...` or `http://localhost:8091/api/v1/...` for staging.

Discovery: `GET /api/v1/openapi.json` (no API key). That document is the only unauthenticated `/api` route. Every other route requires a key.

## Auth

Create and revoke keys only while signed in at `/api-keys` (cookie session). A system admin picks any workspace. The owner of a workspace can create and revoke keys for that workspace only. A regular member cannot. `POST /api/v1/api-keys` and `DELETE /api/v1/api-keys/{id}` always return 403 ProblemDetails, including for an unknown id, so an API key cannot mint or revoke keys. The plaintext is shown once, on that page. The database stores SHA-256 hex of the secret, plus a 12-character prefix for display. Format: `bgt_` plus base64url of 32 random bytes. `createdByUserId` records who created the key. `GET /api/v1/api-keys` lists that key's workspace only and never returns plaintext.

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
- Omit `X-Budget-Plan`, or send `real`, for the real budget. Send a plan id to read and write that plan's overlay. Categories are never plan-scoped. An unknown plan id is 400.
- Creates return 201 and a `Location` header. Deletes, apply, and skip/lock return 204.
- `daysAhead` on projection routes is 1–3650. `GET /api/v1/forecast/overdrafts` uses that same check and defaults to 180, matching the Accounts page.

### Balances

Same formulas as the Accounts and Loans pages (`AccountBalanceRules`):

- Checking and savings: `balance` is the cash balance.
- Credit card: `currentBalance` is the debt. `balance` and `availableCredit` are `creditLimit - currentBalance`, or `0` when there is no limit. Clients cannot set `balance` on a card; the server derives it.
- Loan: `loanBalance` is the principal. `balance` is the principal negated.

Loan amortization reads the stored loan, not a plan overlay.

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

# Loan principal
curl -s -X PUT -H "X-Api-Key: $BUDGET_API_KEY" -H "Content-Type: application/json" \
  -d '{"loanBalance":8000}' \
  http://localhost:8091/api/v1/accounts/5/balance

# Overdraft / over-limit forecast (Accounts page, 180-day default)
curl -s -H "X-Api-Key: $BUDGET_API_KEY" \
  "http://localhost:8091/api/v1/forecast/overdrafts?daysAhead=180"

# Same forecast inside a plan, flagged accounts only
curl -s -H "X-Api-Key: $BUDGET_API_KEY" -H "X-Budget-Plan: 4" \
  "http://localhost:8091/api/v1/forecast/overdrafts?atRiskOnly=true"
```

Account `type` is `Checking`, `Savings`, `CreditCard`, or `Loan`. Category `type` is `Fixed`, `Flexible`, `Savings`, `Investing`, `Exempt`, or `Income`. Frequency strings match the UI: `Daily`, `Weekly`, `Biweekly`, `Monthly`, `Quarterly`, `Semiannually`, `Yearly` (empty means one-time). `frequencyInterval` is the optional multiplier (every 3 weeks is Weekly + 3).

## Overdraft forecast

`GET /api/v1/forecast/overdrafts` is the Accounts-page warning. It does not calculate a second projection. The handler calls `GetAllAccountProjectionSummariesAsync` once, then joins each active account's name, type, cash balance or card debt, and (for cards) limit and available credit.

`asOf` is the UTC date the projection treats as today. `daysAhead` defaults to 180 and must be 1–3650. `atRiskCount` is how many accounts that call flags (`willOverdraft`). `atRiskOnly=true` returns only those rows; `atRiskCount` still counts the full flagged set. Flagged accounts are sorted by `firstOverdraftDate` (then name). The rest follow, sorted by name.

Checking and savings start from the cash balance. `riskKind` is `Overdraft` when the running balance goes below 0. A credit card's running balance is available credit, `creditLimit - currentBalance` (the same figure `AccountBalanceRules` stores on `balance`, except this field stays null when the card has no limit). Below 0 means the card is past its limit, and `riskKind` is `OverLimit`. `currentBalance` on a card is the debt. A card with no limit is `tracked: false`: the projection cannot flag it, so `willOverdraft` stays false and `riskKind` is null. `atRiskOnly=true` omits it.

The generator builds occurrences from 7 days before `asOf` through `asOf + daysAhead`, so a dynamic card payment can see a statement close that already happened. The summary walk then applies only transactions dated from `asOf` through the horizon, and it skips `StatementClose` rows (those are markers for the statement-balance simulation). It includes active expenses, incomes, both sides of transfers (a card payment is a transfer), and each loan's amortization payment on the loan account. A skipped occurrence is left out. A locked transfer side uses the locked amount. `X-Budget-Plan` is applied before that call; real-budget skips and locks are inherited into a plan.

Loans are included when they are active. `currentBalance` is the stored balance, which is the principal negated. The projection's below-zero test still runs on that figure, so a loan it flags is `riskKind` `Overdraft`.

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

## Endpoints

| Method | Path | Notes |
|---|---|---|
| GET | `/api/v1/openapi.json` | Anonymous. OpenAPI document. |
| GET | `/api/v1/me` | User, workspace, active plan. |
| GET | `/api/v1/api-keys` | This key's workspace only. No plaintext. |
| POST | `/api/v1/api-keys` | Always 403. Create keys on the signed-in `/api-keys` page. |
| DELETE | `/api/v1/api-keys/{id}` | Always 403, even for an unknown id. Revoke on the signed-in page. |
| GET, POST | `/api/v1/accounts` | All four account types. |
| GET, PUT, DELETE | `/api/v1/accounts/{id}` | Type cannot change. |
| PUT | `/api/v1/accounts/{id}/balance` | Cash `balance`, card `currentBalance` + `statementBalance`, loan `loanBalance`. |
| GET | `/api/v1/accounts/{id}/amortization` | Loans only. `maxPayments` 1–3600, default 360. |
| GET, POST | `/api/v1/categories` | |
| GET, PUT, DELETE | `/api/v1/categories/{id}` | |
| GET, POST | `/api/v1/expenses` | |
| GET, PUT, DELETE | `/api/v1/expenses/{id}` | |
| GET, POST | `/api/v1/incomes` | `autoPay` maps to `IsAutoPay`. |
| GET, PUT, DELETE | `/api/v1/incomes/{id}` | |
| GET, POST | `/api/v1/transfers` | Dynamic amount type `CurrentBalance` or `StatementBalance`. |
| GET, PUT, DELETE | `/api/v1/transfers/{id}` | |
| GET, POST | `/api/v1/plans` | |
| GET, PUT, DELETE | `/api/v1/plans/{id}` | PUT renames. |
| POST | `/api/v1/plans/{id}/clone` | |
| POST | `/api/v1/plans/{id}/apply` | Writes the overlay onto the real budget and deletes the plan. |
| GET | `/api/v1/projections/summaries` | `daysAhead` default 365. |
| GET | `/api/v1/projections/accounts` | |
| GET | `/api/v1/projections/accounts/{id}` | |
| GET | `/api/v1/projections/accounts/{id}/balance` | Required `date=yyyy-MM-dd`. |
| GET | `/api/v1/projections/accounts/{id}/overdraft` | |
| GET | `/api/v1/projections/cash-flow` | |
| GET | `/api/v1/projections/upcoming-bills` | `daysAhead` default 30. |
| GET | `/api/v1/forecast/overdrafts` | Accounts-page overdraft forecast. `daysAhead` default 180 (1–3650). `atRiskOnly=true` returns only flagged accounts. |
| POST | `/api/v1/projections/skip` | `{ itemType, itemId, occurrenceDate, accountId?, reason? }`. 404 if that item is not in this workspace and active plan. |
| POST | `/api/v1/projections/unskip` | Same 404 rule. |
| POST | `/api/v1/projections/lock` | Requires `accountId` and `amount`. 404 if the item is missing, checked before those fields. |
| POST | `/api/v1/projections/unlock` | Requires `accountId`. Same 404 rule. |
| GET | `/api/v1/analysis` | Monthly-normalized breakdown. |

Skip, unskip, lock, and unlock return 404 ProblemDetails when the expense, income, or transfer does not exist in the key's workspace and active plan. A plan-only item is visible only when `X-Budget-Plan` selects that plan. The check is on the endpoint; `ProjectionService` itself is unchanged.

## Not exposed

Import/export, Plaid linking, pantry, and user administration stay on the Blazor pages. Pantry and Plaid Link are hidden in the UI today.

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

The server should pass through ProblemDetails status and detail, and refuse to log the API key.