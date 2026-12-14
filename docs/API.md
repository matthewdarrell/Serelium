# Budget API (v1)

JSON API for an agent that holds a user's API key. It calls the same Application services as the Blazor UI, so workspace filters, plan overlays, and balance rules match the pages.

Base path: `/api/v1`. Behind the public site the prefix is `/budget`, so the URL is `https://athenity.ddns.net/budget/api/v1/...`. On the LAN there is no prefix: `http://budget.local/api/v1/...` or `http://localhost:8091/api/v1/...` for staging.

Discovery: `GET /api/v1/openapi.json` (no API key). That document is the only unauthenticated `/api` route. Every other route requires a key.

## Auth

Create a key while signed in at `/api-keys` (or `POST /api/v1/api-keys` with a key you already have). The plaintext is shown once. The database stores SHA-256 hex of the secret, plus a 12-character prefix for display. Format: `bgt_` plus base64url of 32 random bytes.

Send either header:

```http
X-Api-Key: bgt_...
Authorization: Bearer bgt_...
```

A key acts as its user and that user's single workspace. It cannot read or change another workspace: those ids look missing and return 404. Revoked keys, unknown keys, locked-out users, and requests with no key return 401 ProblemDetails. Cookie login is unchanged and is not accepted on `/api`.

System admins can list and revoke every user's keys. Other users only see their own.

## Conventions

- JSON, camelCase property names, enums as strings.
- Errors are ProblemDetails. Validation failures are `application/problem+json` with an `errors` object (400).
- `PUT` replaces the editable fields. `PUT /accounts/{id}/balance` is the partial balance update. GET, change, PUT.
- Omit `X-Budget-Plan`, or send `real`, for the real budget. Send a plan id to read and write that plan's overlay. Categories are never plan-scoped. An unknown plan id is 400.
- Creates return 201 and a `Location` header. Deletes, apply, and skip/lock return 204.
- `daysAhead` on projection routes is 1–3650.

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
```

Account `type` is `Checking`, `Savings`, `CreditCard`, or `Loan`. Category `type` is `Fixed`, `Flexible`, `Savings`, `Investing`, `Exempt`, or `Income`. Frequency strings match the UI: `Daily`, `Weekly`, `Biweekly`, `Monthly`, `Quarterly`, `Semiannually`, `Yearly` (empty means one-time). `frequencyInterval` is the optional multiplier (every 3 weeks is Weekly + 3).

## Endpoints

| Method | Path | Notes |
|---|---|---|
| GET | `/api/v1/openapi.json` | Anonymous. OpenAPI document. |
| GET | `/api/v1/me` | User, workspace, active plan. |
| GET | `/api/v1/api-keys` | Own keys. Admins see every user. No plaintext. |
| POST | `/api/v1/api-keys` | Body `{ "name": "laptop" }`. Returns `plaintextKey` once. |
| DELETE | `/api/v1/api-keys/{id}` | Revoke. |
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
| POST | `/api/v1/projections/skip` | `{ itemType, itemId, occurrenceDate, accountId?, reason? }` |
| POST | `/api/v1/projections/unskip` | |
| POST | `/api/v1/projections/lock` | Requires `accountId` and `amount`. |
| POST | `/api/v1/projections/unlock` | Requires `accountId`. |
| GET | `/api/v1/analysis` | Monthly-normalized breakdown. |

Skip and lock do not check that the recurring item exists; that matches the existing projection service. They are stored on the caller's workspace and on the active plan.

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

The server should pass through ProblemDetails status and detail, and refuse to log the API key.