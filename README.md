# Serelium

**An agent-first personal finance, cash-flow projection, and planning platform.**

Serelium holds your financial *plan* — accounts, recurring bills, income, transfers, loans, and what-if scenarios — and projects every balance forward, day by day. It is built so an AI assistant (such as Grok Bot) can operate your budget end-to-end through a structured REST API, while people use a fast Blazor web UI over the same services.

A bank feed only tells you what already happened. Serelium knows the plan: which bills are due when, which amounts are fixed and which are padded estimates, and where the money is supposed to go. Combine the two and an agent can check bills off as they clear, catch bills that quietly went up, and warn you *before* checking goes negative or a card goes over its limit.

> A bank connector only shows what already happened. This app holds the plan, so an agent can run the budget with the user instead of only summarizing spending.
> — from Serelium's own agent onboarding document

---

## Why agent-first

Most budgeting tools are built for human eyes: dashboards, CSV exports, and spreadsheets. An assistant asked to "manage my budget" on top of those ends up scraping screens or re-deriving formulas in chat, and nothing it does is checkable later.

Serelium inverts that. The agent is a first-class client:

| Principle | How Serelium does it |
|---|---|
| **Structured, typed interface** | Versioned JSON API under `/api/v1`, with an OpenAPI document at `/api/v1/openapi.json`. ProblemDetails errors, camelCase JSON, enums as strings. |
| **Self-describing** | `GET /api/v1/onboarding` needs no API key and explains the app, how the user grants a key, every route, how to prompt the user to connect accounts in the agent's financial connector, and how to keep bank data current — as JSON or Markdown. |
| **Deterministic math** | Projections, overdraft forecasts, and loan amortization are computed by the server, on demand. The agent asks for an answer instead of approximating one. |
| **Same rules for agent and human** | The API calls the same Application services as the Blazor UI, so workspace filters, plan overlays, and balance rules match what the pages show. |
| **Checkable, undoable actions** | Every change an agent makes is a visible record in the app. Skips and matches can be reversed with unskip and undo; amount changes are logged in the expense amount history. |
| **Agents bring their own bank data** | There is no built-in bank aggregator. An agent prompts the user to sign in to the agent's financial connector (for example, Plaid in Grok Bot), then posts balances and transactions it obtained itself. |
| **Built-in feedback loop** | Agents file structured feature requests, bugs, and complaints straight into the app's feedback store (see [Agent feedback loop](#agent-feedback-loop)). |

```mermaid
flowchart LR
    Bank["Agent's own bank data<br/>(balances + transactions)"] --> Agent["AI agent"]
    Agent -- "GET /api/v1/onboarding<br/>(no key)" --> API["Serelium API<br/>/api/v1"]
    User["Person<br/>(Blazor UI)"] -- "creates scoped API key" --> Agent
    Agent -- "X-Api-Key" --> API
    User --> UI["Blazor Server UI"]
    UI --> Services["Application services<br/>projections · loans · matching · plans"]
    API --> Services
    Services --> DB[("PostgreSQL")]
    Agent -- "POST /api/v1/feedback" --> FB[("Feedback store")]
    FB --> Review["Daily review →<br/>scoped product work"]
```

---

## Core capabilities

### Agent-first API and onboarding

- **Entry point:** `GET /api/v1/onboarding` (anonymous). Add `?format=markdown` or send `Accept: text/markdown` for a Markdown rendering of the same document. A valid key adds a `connection` object with only `keyValid`, `workspaceId`, and `workspaceName`.
- **OpenAPI:** `GET /api/v1/openapi.json` (anonymous).
- **API keys:** a signed-in workspace owner creates and revokes keys on the `/api-keys` page; the plaintext is shown once and only a SHA-256 hash is stored. Keys are sent as `X-Api-Key: bgt_...` or `Authorization: Bearer bgt_...`. A key is bound to one workspace and acts as that workspace's current owner. The API itself cannot mint or revoke keys (`POST`/`DELETE /api/v1/api-keys` always return 403).
- **Workspace isolation:** a key cannot read or change another workspace's data; foreign ids look missing and return 404. Isolation is enforced by fail-closed Entity Framework Core query filters.
- **Coverage:** accounts (checking, savings, credit card, loan), categories, expenses, incomes, transfers, plans, projections, the overdraft forecast, budget analysis, loans, bank transactions, matches, spend review, and feedback.
- **Financial connector:** onboarding tells the agent to prompt the user to sign in and connect accounts in the agent's connector, to watch for payments to a credit card that is not tracked yet, and to coach statement-balance auto-pay versus a larger carried-debt payoff.

A test (`ApiOnboardingTests`) fails if a registered `/api/v1` route is missing from the onboarding catalog, or if the catalog names a route that is not registered — so the agent's map of the API cannot silently drift from the API.

#### Example: an agent checks for trouble, tests a fix, and reconciles

```bash
BASE=https://budget.example.com

# 1. Learn the app (no key needed)
curl -s "$BASE/api/v1/onboarding?format=markdown"

# 2. Will anything overdraft or go over its limit in the next 180 days?
curl -s -H "X-Api-Key: $BUDGET_API_KEY" \
  "$BASE/api/v1/forecast/overdrafts?daysAhead=180&atRiskOnly=true"

# 3. Try a fix inside a what-if plan without touching the real budget
curl -s -H "X-Api-Key: $BUDGET_API_KEY" -H "X-Budget-Plan: 4" \
  "$BASE/api/v1/forecast/overdrafts?atRiskOnly=true"

# 4. Model paying extra on a loan
curl -s -H "X-Api-Key: $BUDGET_API_KEY" \
  "$BASE/api/v1/loans/1/what-if?extraMonthly=50&lumpSum=1000"

# 5. Post bank transactions the agent fetched itself, then preview matching
curl -s -H "X-Api-Key: $BUDGET_API_KEY" -H "Content-Type: application/json" \
  -d '{"transactions":[{"providerTxnId":"bank-1","providerAccountId":"acc","accountId":1,"date":"2026-12-14","amount":-1500,"name":"EXAMPLE PROPERTY MGMT","pending":false}]}' \
  "$BASE/api/v1/bank-transactions/ingest"
curl -s -X POST -H "X-Api-Key: $BUDGET_API_KEY" \
  "$BASE/api/v1/bank-transactions/match?dryRun=true"
```

### Forward-looking cash-flow projections and overdraft forecasting

- **On-demand projections.** Future balances are calculated in memory from current balances plus recurring expenses, incomes, transfers, and loan payments. Nothing projected is written to the database, so a change to any recurring item is reflected immediately.
- **Every account type.** Checking and savings project cash; credit cards project debt and available credit; loans follow their amortization schedule and debit the paying account.
- **Recurrence rules.** `Daily`, `Weekly`, `Biweekly`, `Monthly`, `Quarterly`, `Semiannually`, `Yearly`, plus a `frequencyInterval` multiplier (every 3 weeks is Weekly + 3). An empty frequency is a one-time item.
- **Dynamic transfers.** A transfer can pay a card's `CurrentBalance` or `StatementBalance`, computed from *projected* balances so chained card payments stay consistent.
- **One-off exceptions.** `POST /api/v1/projections/skip`, `unskip`, `lock`, and `unlock` skip a single occurrence or override its amount for one date, without changing the recurring item.
- **Overdraft and over-limit forecast.** `GET /api/v1/forecast/overdrafts` returns, per account, whether it will go below zero, the first and worst dates and amounts, and a `riskKind` of `Overdraft` (cash accounts) or `OverLimit` (cards). `daysAhead` defaults to 180 and accepts 1–3650; `atRiskOnly=true` returns only flagged accounts.
- **More views.** Per-account projections, balance on a given date, cash flow, upcoming bills (`/api/v1/projections/*`), and a monthly-normalized breakdown at `GET /api/v1/analysis`.

### What-if plans

Budget plans are **overlays** on the real budget, not copies. A plan stores only per-field overrides, plan-only additions, and tombstones, so edits to the real budget flow into every plan unless that plan overrides the specific field. An agent selects a plan with the `X-Budget-Plan` header and can read projections, forecasts, and CRUD through it. Plans can be cloned, and `POST /api/v1/plans/{id}/apply` writes a plan's changes onto the real budget.

### Loan amortization and what-if planning

- **Four interest methods:** `Monthly` (APR/12 per period), `DailySimple` (actual/actual simple interest, 1/365 or 1/366 per day, split across a January 1 boundary), and `DailySimple365` (daily simple interest on a fixed 365-day year, so a leap year costs the same per day), and `DailySimpleBusinessDay` (the `DailySimple` day count on payment dates that move to the next US business day, for SoFi-style ACH AutoPay loans).
- **Contract terms:** original amount, start date, first payment date, maturity date (with a final payment of remaining principal plus interest), accrued interest, and balance as-of date.
- **Payoff-aware syncing:** `PUT /api/v1/accounts/{id}/balance` accepts `payoffBalance` (principal plus accrued interest, as a bank feed reports it) and backs out principal, or `loanBalance` for principal only.
- **Summaries and schedules:** `GET /api/v1/loans/{id}/summary` and `/schedule` return principal, accrued interest, payoff balance, next and final payment, remaining and past schedule rows, a history comparison of expected vs. actual principal, and total lifetime interest.
- **Warnings:** e.g. `PaymentDoesNotCoverInterest`, `BalanceDrift`, `MissingPaymentAccount`, `InterestRateMissing`.
- **What-if:** `GET /api/v1/loans/{id}/what-if?extraMonthly=&lumpSum=` compares the baseline against extra monthly payments and/or a lump sum applied immediately to principal, returning payoff dates, payment counts, total interest, interest saved, and months saved.

### Transaction matching and reconciliation

- **Ingest:** `POST /api/v1/bank-transactions/ingest` upserts up to 1000 transactions idempotently by provider transaction id. Pending rows are stored but never matched.
- **Match:** `POST /api/v1/bank-transactions/match` pairs posted charges with projected expense occurrences by account, date window, name similarity, optional `matchAlias` fragments, and amount. Confident matches are applied automatically and check the occurrence off; uncertain ones (e.g. amount-only or "amount differs") become proposals. `dryRun=true` previews without writing.
- **Review:** `GET /api/v1/matches`, then `confirm`, `reject`, or `undo` a match, or create a manual link with `POST /api/v1/matches`.
- **Amount policies:** each expense has an `amountPolicy` (`Fixed`, `Estimate`, or `Unset`). Fixed recurring bills can be auto-updated when two consecutive matched charges agree on a new amount; other differences are proposed, and every change is recorded in `GET /api/v1/expenses/{id}/amount-history`.

### Agent feedback loop

Agents operating Serelium **always** submit a feedback message when something goes wrong or they find a bug, and they can also report ideas **directly into the app**, where those reports are stored as structured records instead of getting lost in a chat transcript.

- **Submit:** `POST /api/v1/feedback` (API key required) creates a `FeedbackItem` with:
  - `type`: `FeatureRequest`, `Bug`, `Complaint`, or `Other`
  - `source`: `Agent` when the agent noticed it, `User` when the person raised it
  - `title` (max 150) and `description` (max 4000)
  - optional `severity` (`Low`, `Medium`, `High`, `Critical`), `context` (endpoint, request id), and `agentName`
- **Track:** `GET /api/v1/feedback` (newest first, optional `status`) and `GET /api/v1/feedback/{id}`. Status moves through `New` → `Triaged` → `Planned` → `Done` / `WontFix`.
- **Review:** only a system admin changes status and adds an admin note, on the `/admin/feedback` page, which lists feedback from every workspace. The API cannot triage.
- **Guardrails:** text that looks like an API key is rejected; duplicates of the same type, title, and description within 24 hours return 409; a workspace is capped at 20 submissions per rolling hour and 200 per rolling 24 hours (429).

In day-to-day operation, the feedback store is checked about daily. Each new item is reviewed, triaged, and — when it is worth doing — turned into scoped development work. The onboarding document requires every agent to always submit a feedback message when something goes wrong or they find a bug, so the product keeps improving from real agent usage.

```bash
curl -s -H "X-Api-Key: $BUDGET_API_KEY" -H "Content-Type: application/json" \
  -d '{"type":"FeatureRequest","source":"Agent","title":"Show projected low point per account","description":"The forecast flags overdrafts, but a lowest-balance date would help plan transfers.","severity":"Low","context":"GET /api/v1/forecast/overdrafts","agentName":"household-agent"}' \
  https://budget.example.com/api/v1/feedback
```

### Multi-tenant, self-hosted, and cloud-ready

- **Workspaces.** One workspace is one budget (the real budget plus its plans). Several users can share a workspace; each user belongs to one. Cookie login for the UI, API keys for agents.
- **Self-hosted.** Docker Compose runs the app with PostgreSQL. The same parameterized `docker-compose.yml` can run isolated staging and production stacks side by side. Pending EF Core migrations are applied on startup.
- **Hosted SaaS mode (flagged off by default).** With `Saas:Enabled=true`, the app adds web signup, email verification, password reset, Stripe billing with trials and subscription states, rate limits, and a hosted section in the onboarding document.
- **Cloud infrastructure.** `infra/` holds Terraform (1.9, AWS provider 6.75.0, `us-east-1`) with bootstrap, reusable modules (network, ECR, ALB, ECS, RDS, secrets, DNS, SES, observability), and staging/prod environments. `ops/budgetops/` is a Python 3.12 operator CLI for status, deploys, migrations, secrets, parking staging, and cost reporting.

---

## How Serelium is built

Serelium is developed with an agent-operated workflow:

| Role | Who | Responsibilities |
|---|---|---|
| **Product Owner** | The human owner | Sets direction, states what they want in plain terms, and approves anything that goes to production. |
| **Product / Project Manager and dev team lead** | Grok Bot | Turns the owner's asks and agent feedback into scoped tasks, assigns them to developers, reviews and merges their code, verifies changes on staging, and reports outcomes in plain terms — the owner is never asked to review pull requests. |
| **Developers** | Grok Build coding agent instances | Implement each scoped task on an isolated feature branch, add tests, run the full test suite, and hand the branch back for review. |

The git history reflects this: features such as the agent API, onboarding, overdraft forecast, transaction matching, loans, and hosted SaaS landed as `feature/*` branches merged into `master`. Combined with the feedback loop above, agents both *use* Serelium and help *build* it.

---

## Architecture

Clean Architecture: dependencies point inward.

| Layer | Project | Responsibility |
|---|---|---|
| Entities / policy | `BudgetApp.Core` | Entities, domain calculators (recurrence, amortization, matching rules), repository and service ports |
| Use cases | `BudgetApp.Application` | Application services (accounts, projections, loans, plans, matching, spend review, feedback, …) |
| Adapters | `BudgetApp.Infrastructure` | EF Core, ASP.NET Identity, Stripe, SES, repositories, migrations |
| Adapters | `BudgetApp.Web` | Blazor Server UI, Razor Pages, the `/api/v1` endpoints, `Program.cs` |
| Tests | `BudgetApp.Tests` | xUnit unit, integration, API, and architecture tests |

`BudgetApp.Tests/Architecture/LayeringTests.cs` fails if a layer references outward.

**Stack:** .NET 9, Blazor Server, ASP.NET Core Identity, Entity Framework Core 9, PostgreSQL (14 in the self-hosted Compose stack), Docker.

---

## Quick start (Docker Compose)

Requirements: Docker with Compose, and the .NET 9 SDK if you want to run tests outside Docker.

```bash
git clone https://github.com/matthewdarrell/Serelium.git
cd Serelium

# 1. Create an env file for a staging stack
cp .env.example .env.staging
```

In `.env.staging`, set the stack identity and secrets (the example file documents every variable):

```dotenv
STACK_NAME=budget-staging
ENV_FILE=.env.staging
APP_PORT=8091
ASPNETCORE_ENVIRONMENT=Staging
POSTGRES_PASSWORD=<strong-password>
# ConnectionStrings__DefaultConnection: Host must equal <STACK_NAME>-db, password must match POSTGRES_PASSWORD
ADMIN_BOOTSTRAP_PASSWORD=<first-admin-password>
```

```bash
# 2. The compose file attaches to an external network named budget_proxy
docker network create budget_proxy

# 3. Build and start
docker compose -p budget-staging --env-file .env.staging up -d --build
```

Open `http://localhost:8091`, sign in as the bootstrapped system admin, and create an API key on the **API Keys** page. Then point your agent at `http://localhost:8091/api/v1/onboarding`.

The `Makefile` wraps the same commands for isolated staging and production stacks (`make staging-up`, `make prod-up`, `make up-all`), plus backup targets. `docker-compose.yml` is never run bare: always pass `-p <project>` and `--env-file <file>`.

### Local hosted-SaaS stack

```bash
docker compose -f docker-compose.saas.yml up -d --build
powershell -File scripts/saas/smoke-local.ps1
docker compose -f docker-compose.saas.yml down
```

This starts the app with `Saas:Enabled=true` on `http://localhost:8095`, with PostgreSQL, Mailpit (captured email at `http://localhost:8026`), and stripe-mock. Ports bind to `127.0.0.1`, and the credentials in the file are fake local values.

---

## Repository layout

```
BudgetApp.Core/            Entities, domain calculators, ports
BudgetApp.Application/     Use-case services and DTOs
BudgetApp.Infrastructure/  EF Core DbContext, migrations, Identity, billing
BudgetApp.Web/             Blazor UI, Razor Pages, /api/v1 endpoints, onboarding document
BudgetApp.Tests/           xUnit tests (unit, integration, API, architecture, billing)
docs/API.md                Full agent API reference
docs/saas/                 Hosted SaaS architecture, plan, and runbook
infra/                     Terraform for the hosted AWS deployment
ops/budgetops/             Python operator CLI for the hosted deployment
scripts/                   Backups, restore, infra checks, SaaS smoke tests
docker-compose.yml         Self-hosted staging/production stacks
docker-compose.saas.yml    Local hosted-SaaS stack
```

Import/export, pantry, and user administration stay on the Blazor pages and are not exposed through the API.

## Testing

The xUnit suite runs in-process against the EF Core InMemory provider — no Docker, database, or network needed:

```bash
dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj
# or: make test
```

At the time of writing: **848 passed, 0 failed, 9 skipped**.

The `budgetops` tests use moto and do not call AWS:

```bash
cd ops/budgetops
docker run --rm -v "$PWD:/src" -w /src python:3.12-slim sh -c "pip install -e .[test] && pytest -q"
```

Terraform formatting, validation, tflint, and checkov checks run via `scripts/check-infra.ps1`.

## Further reading

- [`docs/API.md`](docs/API.md) — complete agent API reference, conventions, and examples
- [`CLAUDE.md`](CLAUDE.md) — in-depth developer notes on the domain model, projections, and plans
- [`docs/saas/ARCHITECTURE.md`](docs/saas/ARCHITECTURE.md) and [`docs/saas/RUNBOOK.md`](docs/saas/RUNBOOK.md) — hosted SaaS design and operations
- [`infra/README.md`](infra/README.md) and [`ops/budgetops/README.md`](ops/budgetops/README.md) — infrastructure and operator CLI
