# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

BudgetApp is a **projection-only** personal finance management application built with .NET 9 and Blazor Server. It calculates future balance projections from recurring items (Expenses, Incomes, Transfers, Loans) and starts from current balances that the user's agent reports through the API.

**Key Philosophy**: The app projects future balances. It does not keep a full spending ledger. Balances come from:
1. Current account balances (reported by the user's agent through `PUT /api/v1/accounts/{id}/balance`)
2. Recurring financial items (expenses, income, transfers, loans)
3. On-demand calculations (nothing is pre-generated or cached)

A separate feed stores bank and card transactions posted by an outside script. Those rows are matched to expense occurrences so a real charge can check that occurrence off and keep a fixed bill amount current. See **Bank transaction matching** in the Agent API section.

## Architecture

The solution follows Clean Architecture (Uncle Bob): **dependencies point inward**. Inner
projects never mention EF, Identity, Stripe, Blazor, or Docker.

| Circle | Project | Owns |
|---|---|---|
| Entities / policy | **Core** | Entities, domain calculators, **ports** that adapters implement (`I*Repository`, `IUnitOfWork`, `IUserAdministrationService`, session ports) |
| Use cases | **Application** | `IAccountService` / `AccountService` and the rest of the use-case pair. Core only — no EF, Identity, or vendor SDKs |
| Interface adapters | **Infrastructure** | EF, ASP.NET Identity, Stripe, SES. Implements Core ports |
| Interface adapters | **Web** | Blazor, Razor Pages, cookie host, `Program.cs` |

Use-case **interfaces** live in Application. Ports **Infrastructure implements** live in Core (same
idea as repositories). Web injects Core or Application interfaces — never `DbContext` or `UserManager`.

`AddApplication()` / `AddInfrastructure(connectionString)` are the composition-root helpers.
Architecture tests in `BudgetApp.Tests/Architecture/LayeringTests.cs` fail the build if a layer
reaches outward.

### Deployment Options

**PostgreSQL is the only supported database** for staging and production. There is no SQLite and no
local file database. The app runs in Docker. `Program.cs` calls `UseNpgsql` and **throws at startup**
if `ConnectionStrings:DefaultConnection` is missing, unless the host environment is `Testing` and
`Testing:UseInMemory` is true. That pair is the xUnit `WebApplicationFactory` only. Docker sets
`Staging` or `Production` and never takes the InMemory path.

**Active plan persistence:** the what-if plan is remembered in cookie `budget.plan`
(`workspaceId:planId`). Restored in `WorkspaceGate` before pages load so a refresh stays on
the plan. Switching a plan remounts `@Body` (`@key` on ActivePlanId) so the current page
reloads data without navigating away. Logout deletes the cookie.

**Auth / workspaces:** Cookie login (Razor Page `/login`). Username `TheMallard` is the system admin
and owner of the first workspace (existing prod rows are backfilled onto it). A **workspace** is
one budget (Real Budget + what-if plans). Many users can share a workspace; a user has exactly one.
Fail-closed EF query filters: no workspace on the DbContext → no tenant rows. Create extra users
from Admin (`/admin/users`) or, as workspace owner, `/workspace-users`. Bootstrap password:
`ADMIN_BOOTSTRAP_PASSWORD` in `.env.prod` / `.env.staging`. Every Blazor page is `[Authorize]`
(`Components/Pages/_Imports.razor`); `MapRazorComponents` also `.RequireAuthorization()`, so
anonymous requests are challenged to `/login` and never see budget UI. Login is `[AllowAnonymous]`.
Password fields (login, `/admin/users`, `/workspace-users`) have a show/hide button **beside**
the input so it does not cover the 1Password icon.

**Mobile:** shell breakpoint is 641px (same as the hamburger). Page headers use `.page-header` /
`.page-header-actions` so titles and buttons stack on phones. Modals use `modal-fullscreen-sm-down`.
**Accounts / Dashboard** use tappable `.entity-card` lists on phones (desktop keeps tables).
**Projections** keep a table but hide extra columns (`.hide-mobile`); skip/lock sit behind a ⋯
row. **Expenses / Incomes / Transfers** DataTable columns set `HideOnMobile` so phones see
name, amount, next due, and actions. Dead leftover actions removed: credit-card **Make Payment**,
unused **Pay Expense** modal, Dashboard **Quick Actions**, and the **Cash Flow** nav item
(no `/projection` page). CC paydown is a Transfer; do not reintroduce Make Payment.

**Where things run:**
- **Staging** is the development target. Deploy with `make staging-restart` and exercise the app at http://staging.budget.local (or http://localhost:8091). This is where you verify a change actually works.
- **Production** is only touched deliberately, via `make prod-restart`.
- **The xUnit suite** runs in-process against the EF Core InMemory provider — no Docker, no database, no network. `make test` is instant and needs nothing running.

**Docker (staging + production)**: Two isolated PostgreSQL-backed stacks run simultaneously on one host from a single parameterized `docker-compose.yml`, fronted by the homelab Caddy reverse proxy (`C:\Users\Matthew\Projects\homelab`). See **Staging + Production (Local Multi-Stack Docker)** below.
- App container (ASP.NET Core 9) + PostgreSQL 14 Alpine container per stack
- Persistent named volumes per stack: Postgres (`budget-prod_pgdata` / `budget-staging_pgdata`) and Data Protection keys (`budget-prod_dataprotection` / `budget-staging_dataprotection`)
- Automatic health checks and restarts

### Staging + Production (Local Multi-Stack Docker)

Two independent stacks run at once on the local Docker Desktop host, each with its own
app container, Postgres container, and named volume. Staging is LAN-only. Production is
also on the public hostname. Both are reached through the homelab Caddy reverse proxy
(`C:\Users\Matthew\Projects\homelab`), not a compose file in this repo.

| | Production | Staging |
|---|---|---|
| Compose project (`-p`) | `budget-prod` | `budget-staging` |
| Env file | `.env.prod` | `.env.staging` |
| Containers | `budget-prod-web`, `budget-prod-db` | `budget-staging-web`, `budget-staging-db` |
| Volume | `budget-prod_pgdata`, `budget-prod_dataprotection` | `budget-staging_pgdata`, `budget-staging_dataprotection` |
| `ASPNETCORE_ENVIRONMENT` | `Production` | `Staging` |
| Proxied URL | `http://budget.local` | `http://staging.budget.local` |
| Direct host port (fallback) | `http://localhost:8090` | `http://localhost:8091` |

**Data Protection keys.** Identity cookies and antiforgery use ASP.NET Core Data Protection with a stable `SetApplicationName("BudgetApp")`. `docker-compose.yml` sets `DataProtection__KeysPath=/var/budget/dataprotection-keys` and mounts the named volume `dataprotection` there. The compose project name prefixes the volume, same as `pgdata`, so the two stacks do not share a key ring. The Dockerfile creates that directory, `chown`s it to `$APP_UID:app`, and `chmod 700`s it before the publish output is copied. The aspnet image has no `USER`, so the process runs as root and can write the mount; a new volume inherits the directory's owner. The xUnit host (`Testing` + `Testing:UseInMemory`) does not persist keys. If the path is unset outside that host, the ring stays ephemeral so `dotnet ef` and a local process still start. **The first deploy of this change logs every signed-in user out once**: the previous key ring lived only inside the container, and the application name is now explicit. Later container recreates keep the session. Do not delete the `dataprotection` volume; that logs everyone out again.

**How isolation works**: one `docker-compose.yml` template with `${VAR}` interpolation is
run twice with different `-p <project>` + `--env-file`. The compose project name namespaces
container/volume/network names so the two stacks never collide. Postgres is **not** published
to the host (reach it via `docker exec` or the internal network). Each `.env.*` file serves
double duty: it feeds compose interpolation (`--env-file`) **and** is injected into the app
container (`env_file:` → `${ENV_FILE}`) so `ConnectionStrings__DefaultConnection`
and `ASPNETCORE_ENVIRONMENT` reach the process. The connection string's `Host=` must equal the
stack's db container name (`budget-prod-db` / `budget-staging-db`) — both for container DNS and
for the `Host=` → Npgsql auto-detection in `Program.cs`.

**Reverse proxy**: Caddy runs from `C:\Users\Matthew\Projects\homelab` (`budget-caddy` on ports
80 and 443, `Caddyfile` in that repo). Caddy and both app containers share an **external** Docker
network `budget_proxy` (create once: `make net-create`), so Caddy resolves `budget-prod-web` /
`budget-staging-web` by name. `make up-all` / `make down-all` do not start or stop that proxy.
Stopping Budget leaves Jellyfin's public paths up.

**Hostnames**:
- `http://budget.local` / `http://staging.budget.local` — explicit HTTP in the homelab Caddyfile (LAN).
  App is served at `/` (no path prefix).
- `https://athenity.ddns.net/budget` — production on the public hostname, Let's Encrypt
  (No-IP DDNS). Requires Deco port-forward of **80 and 443** to this PC. Staging is never
  published on the DDNS name. `/` on that host redirects to `/budget/`. Other homelab apps
  (Jellyfin, Seerr) have their own blocks on the same hostname, edited in the homelab repo.

**Public path prefix (`/budget`)**: Caddy `handle_path /budget/*` strips the prefix and sets
`X-Forwarded-Prefix: /budget`. `Program.cs` copies that into `Request.PathBase` so cookies,
login redirects, and Blazor `<base href>` all emit `/budget/...`. LAN requests have no such
header, so PathBase stays empty. Do not hard-code `/budget` in the app.

**HTTPS/HSTS**: the app process stays HTTP on 8080. Caddy terminates TLS for the public hostname
and sets HSTS **only** on that site. Do **not** set `Security:EnableHttpsRedirect` — that would
HSTS `budget.local` and break LAN HTTP. `UseForwardedHeaders` trusts the Docker proxy hop so
`X-Forwarded-Proto=https` reaches Identity cookies.

**Secrets**: `.env.prod` / `.env.staging` are git-ignored; `.env.example` is the committed
template. Each stack has a distinct Postgres password, and each supplies its own
`ConnectionStrings__DefaultConnection` — base `appsettings.json` deliberately has **no**
connection string, so an app with a missing env file fails fast instead of falling back to
something wrong.

**Makefile targets**: `make up-all` (net + both stacks + backup sidecar), `make down-all`,
`make net-create`, `make prod-up|prod-down|prod-restart|prod-logs` (and `staging-*`),
`make backup-up|backup-down|backup-now|backup-restore`,
`make copy-prod-to-staging`. The Caddy proxy is not a target here. It lives in
`C:\Users\Matthew\Projects\homelab`. Legacy `make run|stop|restart|build|logs|clean` alias the
production stack. `make prod-up` / `make prod-restart` also start the backup sidecar;
`make prod-down` stops it first so the prod internal network can be removed.

**Copy prod → staging**: `scripts/copy-prod-to-staging.ps1` (via `make copy-prod-to-staging`)
`pg_dump`s prod and restores into staging using `docker cp` (byte-safe, no host port). It
requires typing `staging` to confirm; prod is only ever read. Before restore it drops and
recreates staging's `public` schema only, so a staging database that already has newer
migrations (extra tables and foreign keys) still refreshes.

**Production backups**: a prod-only Caddy-style sidecar (`docker-compose.backup.yml`, container
`budget-prod-backup`) cron-dumps `budget-prod-db` at 03:00 (`BACKUP_TZ`, default America/New_York)
with `pg_dump -Fc` into a **host** folder (`BACKUP_DIR`, default `C:/Users/Matthew/Backups/budget`).
Files are `budget-prod-YYYYMMDD-HHMMSS.dump`, kept for `BACKUP_KEEP_DAYS` (default 14). This is
disaster recovery — not the Dashboard JSON export, which is a partial portable snapshot. Restore
with `make backup-restore FILE=...` (staging by default; `TARGET=prod` requires typing `prod`).
`make clean` does **not** delete `BACKUP_DIR`.

**LAN name resolution** (external, one-time — not built by the app): give this PC a static LAN
IP (DHCP reservation), then either add `budget.local` + `staging.budget.local` DNS entries on
the router (works for all devices) or add them to each device's hosts file
(`C:\Windows\System32\drivers\etc\hosts`). If `.local`/mDNS conflicts on the network, use
`budget.lan` instead and update the homelab `Caddyfile`.

### Dependency Flow
```
Core (entities + ports)
  ↑
  Application (use cases)     Infrastructure (EF, Identity, Stripe)
  ↑
  Web (UI + composition root)
```

### Key Patterns

**Repository Pattern**: All data access goes through repositories implementing `IRepository<T>` and specialized interfaces (`IAccountRepository`, `ICreditCardRepository`, etc.)

**Unit of Work**: `IUnitOfWork` coordinates repositories and provides transaction management. Access repositories via `UnitOfWork.Accounts`, `UnitOfWork.CreditCards`, etc.

**Service Layer**: Application services contain business logic and use repositories through the Unit of Work pattern:
- Core Services: `IAccountService`, `ICreditCardService`, `IExpenseService`, `IIncomeService`, `ITransferService`, `IProjectionService`
- Plan Services: `IBudgetPlanService`, `IBudgetAnalysisService`, `IPlanContextService`
- Data Services: `IImportExportService`, `IApiKeyService`

**IMPORTANT**: There is no legacy `TransactionService`. Projected occurrences are still calculated on demand and are not stored as `Transaction` rows. Bank charges from an outside feed live in `BankTransaction` and are matched by `ITransactionMatchService` / `IBankTransactionService`.

## Agent API (`/api/v1`)

A versioned JSON API so an agent with a user's API key can do the budget work the UI does: accounts (all four types, including credit-card and loan fields and balance updates), expenses, incomes, transfers, categories, plans and their overlays, projections, analysis, the Accounts-page overdraft forecast, bank-transaction ingest plus matching, and spend review. Endpoints call Application services. They do not reimplement plan rules, balance math, the projection, or the match rules.

**Global docs version.** `ApiVersionInfo.DocsVersion` is one value for the whole `/api/v1` surface. `ApiDocsVersionMiddleware` stamps every `/api/v1/*` response, including docs, onboarding, and 401s, with `X-Serelium-Docs-Version`, `X-Serelium-App-Version`, and `X-Serelium-Docs-Url` (PathBase-aware, path `/api/v1/docs`). A stale optional request header `X-Serelium-Known-Docs-Version` adds `X-Serelium-Docs-Update-Available: true` and `X-Serelium-Docs-Notice`. `GET /api/v1/docs` and `GET /api/v1/onboarding` return `docsVersion`, `appVersion`, and `changelog` (newest first). `GET /api/v1/me` returns `docsVersion` and `appVersion`. Bump the version and add a changelog row when a new API or recommended workflow ships.

**New agents start at `GET /api/v1/docs` (no API key).** `GET /api/v1/onboarding` is the same document, kept so existing agents never break. It describes the app, the signed-in `/api-keys` steps for creating a key, every `/api/v1` route, how to prompt the user to connect financial accounts in the agent's connector (for example, Plaid in Grok Bot; do not ask them to link a bank inside this app), how to watch for payments to a credit card that is not tracked yet, how to coach statement-balance auto-pay versus a larger carried-debt payoff, and how to push balances and bank transactions in. `?format=markdown` or `Accept: text/markdown` returns `text/markdown; charset=utf-8` rendered from the same object as the JSON. A valid key adds `connection` with `keyValid`, `workspaceId`, and `workspaceName` only. An invalid key does not 401; the body stays anonymous and has no `connection`. The handler does not set `IWorkspaceContext`. `ApiWorkspaceMiddleware` skips `/api/v1/docs` and `/api/v1/onboarding` the same way it skips OpenAPI, so `X-Budget-Plan` is ignored and no tenant query runs on the anonymous path. A presented key is checked with `IApiKeyService.AuthenticateAsync` (hash lookup, then the workspace name). Only a usable key adds `connection`.

When `Saas:Enabled` is true, `OnboardingDocumentBuilder` adds `hosted` (omitted from JSON when the flag is off) and `OnboardingEndpoints` builds absolute URLs from `Saas:PublicBaseUrl` via `SaasLinks.BaseUrl`. That section covers web signup, email verification, password reset, the trial and each subscription status, the 402 ProblemDetails body, what a gated workspace can still do, the signed-in `/api-keys` flow, prompting the user to connect financial accounts in the agent's connector, `GET /api/v1/billing`, rate limits and 429 `Retry-After`, tenant isolation, feedback, and the DRAFT `/terms` and `/privacy` pages. `GET /api/v1/me` then includes `subscriptionStatus` and `writesAllowed`, described only in that section. The personal document does not mention signup or those fields. Neither document returns tenant names, counts, keys, emails, or Stripe ids. The webhook and the local-smoke route are not catalog rows.

The route list is `OnboardingCatalog` in the Web project. Adding a `/api/v1` route requires a catalog row in the same change. `ApiOnboardingTests` fails if any registered `/api/v1` route other than `openapi.json` is missing from the catalog, or if the catalog lists a route that is not registered.

`POST /api/v1/feedback` (API key required) files a feature request, bug, or complaint for the key's workspace. Agent-facing docs (`GET /api/v1/docs` and `GET /api/v1/onboarding`) require agents to **always** submit a feedback message whenever something goes wrong or they find a bug, using `type: "Bug"` and `source: "Agent"`. `source` is `Agent` when the agent raised it and `User` when the user did. The API lists that workspace's own rows (`GET /api/v1/feedback`, optional `status`, newest first, limit 1–200 default 200) and reads one (`GET /api/v1/feedback/{id}`, 404 outside the workspace). It cannot change status: PUT, PATCH, and DELETE are not registered. A system admin sets status (`New`, `Triaged`, `Planned`, `Done`, `WontFix`) and an admin note on `/admin/feedback`. Responses never include `submittedByUserId`, `apiKeyId`, or `adminNote`. A title or description that looks like an API key (`bgt_` plus 20 or more url-safe characters) is 400 and is not stored. The same workspace, type, title, and description within 24 hours is 409 and names the existing id. More than 20 submissions in a rolling hour, or 200 in a rolling 24 hours, is 429. Both caps are counted from stored rows in `FeedbackService`, not from middleware.

`GET /api/v1/bank-transactions/categories` audits posted spending by Plaid category. Merchants collapse by the spend-review merchant key so repeated charges become one row with count, total, average, first/last seen, and a sample raw name. Default window is the last 90 days through UTC today. `days` is 1–730; `startDate`/`endDate` (`from`/`to` aliases) select an explicit window. Responses add `windowDays`, `earliestTransactionDate`, and `effectiveDays`. `monthlyEquivalent` scales to `effectiveDays`. `includeExcluded` defaults to false and reuses spend-review exclusions. Coverage (`isCovered`, `coveredByExpenseIds`, `coveredByExpenseNames`) uses `SpendReviewRules.CoversCategory`: an expense is listed only when its name, description, or alias matches the category, or when it covers a meaningful share of that category's charges. Charge coverage requires an alias, a full expense or merchant name match, a partial name match with a close occurrence amount, or an Estimate category match. A similar dollar amount alone does not attribute the category. A single unrelated merchant or a loose substring does not attribute the category. Estimate coverage requires a full name-token match, an alias, a merchant hit, or a category hit; a partial token such as `food` in `Fast Food` vs `Whole Foods` is not enough. `GET /api/v1/bank-transactions` accepts optional `category`, `merchant`, and `offset` for drill-down; omitting them keeps the previous list. The category audit rejects `X-Budget-Plan` other than real. There is no Blazor page.

`GET /api/v1/spend-review` (`days` default 90, range 1–730; `lookbackDays` alias; optional `startDate`/`endDate`) reviews posted bank transactions on the real budget. Responses add `windowDays`, `earliestTransactionDate`, and `effectiveDays`. Monthly averages and the unbudgeted-category floor scale to `effectiveDays`. It returns `missingRecurring` (uncovered repeating charges plus a `POST /expenses` body), `unbudgetedCategories` (bank categories whose monthly-equivalent spend meets `unbudgetedCategoryMinMonthly`, default 100, plus an Estimate expense body), and `budgetDrift` (existing expenses whose actual monthly spend misses both `driftMinPercent` default 15 and `driftMinMonthlyAmount` default 15, plus a PATCH body). It also returns `incomeReview` and `transferReview`, each with `missingRecurring`, `drift`, and `stale`, plus `incomeReviewCount` and `transferReviewCount`. `findingCount` stays the expense finding total. Drift compares Fixed bills by typical occurrence amount and keeps `suggestedUpdate.Amount` in the expense's own frequency, including yearly bills whose cadence exceeds the lookback. Each charge is assigned to at most one expense; Fixed coverage requires a name or alias hit and an amount within 25%. Estimate expenses cover by alias, name, description, merchant, or bank category. Ended expenses (`EndDate` before today) are omitted. Missing recurring requires consistent gaps across distinct billing cycles and ignores bursts clustered within a few days. Cross-account coverage applies when alias/name and amount match. A pass-through leg (the same Fixed/Unset bill posted on a second account within ±3 days, within 2% of both the covered charge and the budgeted amount, and sharing the covered charge's Plaid category or a distinctive merchant/description token of 3+ characters outside generic words such as `payment`, `card`, `purchase`, `debit`, `credit`, `online`, `pos`, `store`, such as Bilt rent on the card plus its checking funding; unrelated small charges with near-equal amounts never pair) counts as covered; the covered partner may sit up to 3 days outside the window. A charge whose merchant has an active Merchant dismissal stays out of `unbudgetedCategories` on every window, not only when the window is long enough to form a cadence. Expense findings exclude income, refunds, credits, internal transfers, and credit-card payments. Income review looks at inflows after dropping refunds, reversals, card payments, loan-payment credits, and paired transfer legs, and skips missing-income streams under $10. Stale and drift checks for a budgeted Income also search statement credits, refunds, and TRANSFER_IN deposits. Transfer review pairs opposite-sign same-amount legs across linked accounts within ±3 days only when at least one leg looks like a transfer; two credit-card retail purchases or refunds never pair, and a credit-card purchase in a merchant category (medical, dining, merchandise, services, entertainment, travel, transportation, personal care, rent and utilities, home improvement) is never the source leg of a transfer into checking or savings, so a medical charge and a same-amount HSA reimbursement stay unpaired. Transfer keywords such as `ach`, `wire`, `xfer`, `venmo`, `zelle`, `transfer`, `payment`, and `autopay` match on word boundaries, so `Nacho` is not an ACH hit and `Wireless` is not a wire hit. A retail, dining, travel, entertainment, transportation, or personal-care Plaid category is never a transfer from a name keyword alone. Missing recurring transfers need consistent occurrence amounts. `includeDismissed` defaults to false. Active permanent dismissals and unexpired snoozes stay hidden; expired snoozes resurface. `POST /api/v1/spend-review/dismissals` upserts a Merchant, Category, Drift, Income, IncomeDrift, IncomeStale, Transfer, TransferDrift, or TransferStale dismissal (`snoozeUntil` null is permanent). `GET` lists them (`includeExpired`). `DELETE .../dismissals/{id}` restores the finding. These routes reject `X-Budget-Plan` other than real. There is no Blazor page.

Curl examples and the endpoint table: `docs/API.md`. The machine-readable contract is `GET /api/v1/openapi.json` (anonymous). `GET /api/v1/docs` and `GET /api/v1/onboarding` are the other anonymous `/api` routes. Every other `/api` route requires a key.

### Auth

Each key belongs to one workspace (`ApiKey.WorkspaceId`). `ApiKeySecrets` generates `bgt_` + 32 random bytes (base64url) and stores SHA-256 hex (`Convert.ToHexString`) plus a 12-character display prefix. The plaintext is returned only from the signed-in `/api-keys` page, which holds it in component state until the user leaves the page or creates another key. It is not written to the database or to browser storage. Revoke sets `RevokedAt`. Lookup is by the unique `KeyHash`, before any workspace filter, so `ApiKey` is not `IWorkspaceScoped`.

**Who may manage keys.** Create and revoke happen only on `/api-keys` with the cookie session. A system admin (`IsSystemAdmin`) picks any workspace. The owner of a workspace (`IsWorkspaceOwner`, and that workspace is theirs) manages keys for their own workspace only. A regular member sees an explanation and cannot create or revoke. `POST /api/v1/api-keys` and `DELETE /api/v1/api-keys/{id}` always return 403 ProblemDetails, including for an unknown id, so a key cannot mint or revoke keys. `GET /api/v1/api-keys` is read-only and lists **only the key's workspace**. It never returns plaintext. A signed-in system admin still sees every workspace's keys on the Blazor page (`ListForActorAsync`). An API key never does, even when the workspace owner is also the system admin.

**Attribution.** A key acts as the **current owner** of its stored workspace. `AuthenticateAsync` loads that owner, and `ApiKeyAuthenticationHandler` copies `workspace_id` and `is_workspace_owner` only. It does not copy `is_system_admin`, so a key for workspace X cannot administer other workspaces. `IWorkspaceContext` therefore has the owner's user id, `IsWorkspaceOwner = true`, and `IsSystemAdmin = false`. Moving the creating user to another workspace does not move the key.

**When the owner or creator changes.** Authentication returns null (401) and leaves the key in place when the workspace is missing, the workspace has no owner, the owner is locked out, or the owner's `WorkspaceId` is no longer the key's workspace. An owner change is picked up on the next request. `CreatedByUserId` records the creator for audit and has no foreign key. `UserId` is still the creator and still cascades from `AspNetUsers` (`AddApiKeys`). The app has no user-delete feature; deleting that Identity user would delete the keys they created. `LastUsedAt` is written at most once a minute (`ApiKeyService.LastUsedWriteInterval`) from the row already loaded during authentication, with no extra read.

`ApiWorkspaceMiddleware` writes `IWorkspaceContext` (and optional `X-Budget-Plan` onto `IPlanContextService`) **before** the endpoint resolves services. `UnitOfWork` is transient and copies those values into its own `DbContext` in the constructor, so an endpoint filter is too late.

Send `X-Api-Key` or `Authorization: Bearer`. The `ApiKey` authorization policy names that scheme only, so a missing key is 401 JSON and not a redirect to `/login`. Cookie auth (`budget.auth`, `IdentityConstants.ApplicationScheme`) is unchanged and is not accepted on `/api`. A revoked key, an unknown key, or a key that fails the owner checks above is rejected. Cross-workspace ids are invisible to the query filters and return 404. Skip, unskip, lock, and unlock also return 404 when the expense, income, transfer, or loan is not in the key's workspace and active plan. `itemType` `Loan` uses the loan account id. A loan skip removes both sides of that date. A loan lock replaces both amounts and does not re-amortize later payments; unlock must send the same `accountId`. An Expense or Income lock takes `amount` and/or `dateOverride` (`YYYY-MM-DD`, the actual payment day; see **Expense and Income Occurrence Locks**). Its `accountId` is optional and, when sent, must be the item's own account (400 otherwise); the stored exception always has `AccountId` null. `amount` must be > 0. Transfer and Loan locks still require `accountId` and `amount`, and `dateOverride` is 400 for them. The endpoint checks existence; `ProjectionService` stores the exception. `occurrenceDate` accepts `YYYY-MM-DD` or a full ISO timestamp. A date-only value is that calendar day at 00:00 UTC. The four methods normalize first (Unspecified tagged UTC, Local converted to UTC, then the UTC calendar day) so a lookup uses the same value as the write.

`GET /api/v1/openapi.json`, `GET /api/v1/docs`, and `GET /api/v1/onboarding` are the exceptions: they expose no workspace data. Docs and onboarding may add the key's workspace id and name when the key is valid. They never return accounts, expenses, the key, or a secret.

### Conventions

- camelCase JSON, ProblemDetails, DataAnnotations on `BudgetApp.Web.Api.V1` request models.
- `X-Budget-Plan: <id>` selects a plan overlay. Omit it or send `real` for the real budget. Unknown plan → 400. Categories ignore the header.
- Credit card: `CurrentBalance` is debt; `Balance` is available credit (`CreditLimit - CurrentBalance`, or 0 if there is no limit). Loan: `LoanBalance` is principal; `Balance` is `-LoanBalance`. Payoff is principal plus `AccruedInterest`. Both formulas live in `AccountBalanceRules` and are what Accounts.razor and Loans.razor save. `PUT /accounts/{id}/balance` goes through `IAccountService` so a plan overlay applies. `loanBalance` sets principal and clears accrued interest and the as-of date. `payoffBalance` (optional `asOf`) backs principal out with the daily formula for every interest method and stores the split. A bank-feed loan balance includes accrued interest, so a sync sends `payoffBalance`, never `loanBalance`. Do not use `LoanService.UpdateLoanBalanceAsync` from the API — it sets principal and does not negate `Balance`.
- Account delete is soft on the real budget. Recurring-item delete is hard on the real budget and a tombstone in a plan.
- Loan amortization, summary, and what-if use `LoanAmortizationCalculator` and read the stored loan. They are not plan-overlay aware. `originalAmount`, `startDate`, `firstPaymentDate`, `maturityDate`, `accruedInterest`, `balanceAsOfDate`, and `interestMethod` are nullable real-budget columns (not overlay fields). Null or `Monthly` interest is APR/12. `DailySimple` is actual/actual (each day is 1/365 or 1/366 of the calendar year it falls in). `DailySimple365` is the same daily simple interest on a fixed 365-day year (each day is 1/365, including in a leap year, no January 1 split) for lenders whose schedule does not count leap days differently; it is a third string value in the same `InterestMethod` column (no migration). `DailySimpleBusinessDay` is the `DailySimple` day count on payment dates that move forward to the next US business day (weekend or Federal Reserve bank holiday, `BudgetApp.Core/Common/UsBankCalendar.cs`: eleven holidays, Saturday observed Friday, Sunday observed Monday, so New Year's Day can be observed 31 December). `LoanAmortizationCalculator.PaymentDateFor(scheduled, method)` is the one place a scheduled payment day becomes the actual date; `Calculate` keeps the nominal payment day each month (a shift never carries forward), accrues each period from the previous actual payment date (or the start date) to the shifted date, and puts the shifted date on every row, so `LoanService`, the what-if, `BuildHistory`, and `ProjectionService` (which calls `Calculate`) agree. `PaymentIsAhead` and `AccrualAnchor` use the shifted date so as-of days between a scheduled day and its shifted day behave. `firstPaymentDate`, `loanPaymentDay`, and `maturityDate` stay scheduled (contractual) days; a loan skip or lock keys on the shifted row date. The column is widened to 32 by migration `WidenLoanInterestMethod` (`DailySimpleBusinessDay` is 22 characters). The original schedule's first payment is `firstPaymentDate` when set; otherwise the first payment day at least one full month after `startDate`, with daily interest accruing from the start date. When `maturityDate` is set, the payment on that date is the final one (remaining principal plus that period's interest) and nothing is scheduled after it. A plan-context PUT still succeeds and does not change those columns. A plan-context PATCH that includes `originalAmount` or `startDate` is 400 with the original detail string. A plan-context PATCH that includes `accruedInterest`, `balanceAsOfDate`, or `interestMethod` is 400. A plan-context PATCH that includes `firstPaymentDate` or `maturityDate` is 400 with its own detail string. A plan-context `payoffBalance` is 400. A plan-context `loanBalance` overlays principal only and does not clear real accrued interest. `GET /api/v1/loans`, `/loans/{id}/summary`, `/loans/{id}/schedule`, and `/loans/{id}/what-if` are the loan routes. Summary adds `principal`, `accruedInterest`, `accruedInterestEstimated`, `balanceAsOfDate`, `payoffBalance`, `interestMethod`, `nextPayment`, `finalPayment`, the effective `firstPaymentDate`, `firstPaymentDateStored`, and `maturityDate`. Schedule keeps `payments` as the remaining rows and adds `pastPayments` (the last past row carries `balanceAdjustment` when the simulated principal differs from the actual principal by more than one cent), `history` (including `adjustmentApplied`), and `lifetimeInterestPaidEstimate` (`includePast=false` omits past rows). The remaining term is full (1200-payment safety cap only). `GET /accounts/{id}/amortization` still honors `maxPayments` (default 360). The what-if lump sum reduces principal immediately on the as-of date. `interestPaidThisYearEstimate` and `lifetimeInterestPaidEstimate` are estimates. Balance drift compares stored principal to the original schedule and warns only when the absolute difference is greater than $5, never the payoff. Do not keep a loan payment as an expense once `paymentAccountId` is set.
- `daysAhead` on projection routes and on `GET /api/v1/forecast/overdrafts` is 1–3650. The forecast defaults to 180, matching the Accounts page. The other projection routes keep their own defaults.

### Overdraft forecast

`GET /api/v1/forecast/overdrafts` (`daysAhead`, optional `atRiskOnly=true`) is the Accounts-page warning, exposed in one call. It calls `ProjectionService.GetAllAccountProjectionSummariesAsync` once and joins account metadata from `IAccountService` (id, name, type, cash balance or card debt, and for cards `creditLimit` / `availableCredit`). It does not run a second projection and it does not redo the running-balance math.

`asOf` is that projection's UTC today. `atRiskCount` is how many accounts the summary flags (`WillOverdraft`). Flagged rows sort by `firstOverdraftDate`, then name; the rest sort by name. `atRiskOnly=true` drops the unflagged rows and leaves `atRiskCount` as the full flagged count.

Checking and savings: the summary starts at the cash balance and `riskKind` is `Overdraft` when it goes below 0. Credit cards: the summary's running balance is available credit (`CreditLimit - CurrentBalance`, the figure `AccountBalanceRules` stores on `Balance`). Below 0 is over the limit and `riskKind` is `OverLimit`. `availableCredit` on the response stays null when the card has no limit (`Balance` stores 0 in that case). A no-limit card is `tracked: false` because the summary cannot flag it — `WillOverdraft` stays false and every overdraft field stays null. Loans stay in the list with `tracked: false`. A loan never tracks overdraft: `WillOverdraft` is false, `riskKind` is null, and every overdraft date and amount is null. `currentBalance` and `projectedBalance` for a loan stay the stored balance (principal negated). `GET /projections/accounts/{id}/overdraft` returns the same non-flag for a loan.

What that one call counts: `GenerateProjectedTransactionsInMemory` builds occurrences from 7 days before today through today + `daysAhead` (the look-back lets a dynamic card payment see a statement close that already happened). The summary is then read off the same per-account rows that `GET /projections/accounts/{id}`, `/all-projections`, and `AccountDetail` show (`ProjectionService.BuildLedgerRows`): an `Initial` row dated today at the stored balance, then past-due rows, then transactions dated from today through the horizon. The look-back week is a buffer for charges that are expected but not posted: an expense, income, or transfer side dated today-7..today-1 that is not skipped (`RecurringItemException`) and has no Applied or Proposed `TransactionMatch` is still generated and is applied on today (`ProjectionItem.EffectiveDate` = today, `IsPastDue` = true, `Date` keeps the scheduled day so skip and lock still key on it). Skipped and matched occurrences are never generated, so they are never applied to a running balance or to the engine's card debt state. A Proposed match excludes the occurrence; reject or undo brings it back with no extra code because the match stops being active. Matching is expense-only; incomes and transfers leave the buffer only by a manual skip. The engine walk orders by `EffectiveDate` (`OrderForWalk`), so a past-due card charge hits debt on today, after any look-back statement close. `StatementClose` rows are markers for the statement-balance simulation, not amounts. `ProjectedBalance` is the last row; first and worst overdraft are the first and lowest rows below zero, dated by `EffectiveDate`, including the `Initial` row, so an overdraft date is never in the past. Cash flow and all-accounts rows carry the same past-due rows. `AccountDetail` and `AllProjections` show a **Past due** badge. A no-limit card reports `ProjectedBalance` 0 like its rows. `GetProjectedBalanceAsync`, `WillAccountOverdraftAsync`, and `GetNextOverdraftDateAsync` read the same walk. `ProjectionLedgerConsistencyTests` and `ApiProjectionConsistencyTests` pin that agreement. Included: active expenses, incomes, both sides of transfers (card payments are transfers), and each loan payment. The loan-side amount is the principal portion from that loan's interest method, because the loan's stored `Balance` is `-LoanBalance` and the running balance must track the schedule's remaining principal negated. When `PaymentAccountId` is set and that account is active, the scheduled payment (the final payment is remaining principal plus that period's interest, so it can be smaller or, on a maturity date, larger) is debited there on the same date, so a checking account can show an overdraft caused by the loan. A credit card used as the paying account takes that debit as a normal charge. Skipped occurrences are omitted. A loan skip removes both sides. A loan lock replaces both magnitudes and does not re-amortize later payments. A locked transfer side uses the locked amount. `X-Budget-Plan` is set before the call, so the overlay applies. Real-budget skips and locks are inherited into a plan. Do not also keep the loan payment as an expense.

### Bank transaction matching

`POST /api/v1/bank-transactions/ingest` upserts rows by `(workspace, providerTxnId)` (max 1000). Pending rows are stored and never matched. `removePendingOlderThanDays` (default 10) deletes stale unmatched pending rows. `accountId` must be a real-budget account in the caller's workspace.

`POST /api/v1/bank-transactions/match` runs only on the real budget. A non-real `X-Budget-Plan` is 400 on match, confirm, reject, undo, manual link, spend review, and the category audit. The same 400 is thrown inside `TransactionMatchService` if a plan is already active. Occurrence dates come from `RecurrenceCalculator.OccurrenceDates`, which `ProjectionService` also calls. Occurrences go through `OccurrenceOverrides.Resolve` (shared with the projection), so a locked expense occurrence is classified against `AmountOverride ?? expense.Amount` and placed in the -7/+5 window (and the date-distance sort) by `DateOverride ?? scheduled day`; a scheduled day outside the window still matches when its lock moves it in. The match's `OccurrenceDate` stays the scheduled day. Manual link reports `amountDelta` against the locked amount. An Applied match checks the occurrence off with `SkipProjectedItemAsync` on the scheduled day (`Reason` `auto-match <providerTxnId>`); a lock there becomes that skip. `recurringItemExceptionId` is set when that call created the skip or converted a lock into it. Undo unskips only in those cases, so a converted lock comes back unlocked at its scheduled amount and day.

`Expense.AmountPolicy` (`Fixed`, `Estimate`, `Unset`, default `Unset`) and `Expense.MatchAlias` (pipe-separated bank fragments, max 200) are real-budget columns. They are not on `ExpenseOverride`. `PUT /expenses/{id}` keeps them when the body omits them. `PATCH /expenses/{id}` and `PATCH /accounts/{id}` change only properties present in the JSON. Explicit null clears a nullable field. A real-budget PATCH that changes `amount` writes `ExpenseAmountHistory` with source `Manual`.

`ExpenseService.UpdateExpenseAsync` is not a partial update. It copies `AmountPolicy` and `MatchAlias` from the incoming expense onto the real row, including when a plan is active. Callers that build a new `Expense` must pass the current values, or the save resets policy to `Unset` and clears the alias. The expenses page edit and duplicate modals copy both. Inline category and payment-account edits pass the loaded row, which already has them. Applying a plan copies only override fields and leaves the two columns. JSON export serializes the full expense, so both fields round-trip; an older file that omits them imports as `Unset` and null. The expenses TSV bulk import only inserts new rows and has no columns for them, so those new rows stay `Unset` with no alias.

Estimate expenses match only by alias, at any amount, and are never amount-updated. Fixed bills auto-apply an exact name match and a name match within 2%. A name match within 25% past that, and any Unset near match, is Proposed (`amount differs`) until confirm. Two consecutive equal Fixed charges within 25% (monthly, weekly, and shorter — not yearly, quarterly, semiannual, or a 3-month-or-longer interval) update `Expense.Amount` and log source `AutoUpdate`. `dryRun=true` reports the same result and writes nothing.

`GET /expenses/{id}/amount-history` lists those changes. Match items also include `note` and `recurringItemExceptionId`. `expense.amount` on a match is the budgeted figure at classification time. Rules, curl examples, and the unmatched-occurrence window are in `docs/API.md`.

### Where it lives

| Piece | Location |
|---|---|
| Entity | `BudgetApp.Core/Entities/ApiKey.cs` (`WorkspaceId`, `CreatedByUserId`; not `IWorkspaceScoped`, no query filter) |
| Ports | `IApiKeyRepository`, `IApiKeyUserLookup`, `IBankTransactionRepository` (`GetInRangeAsync`, `GetEarliestPostedDateAsync` on the `(WorkspaceId, PostedDate)` index) in Core |
| Use case | `IApiKeyService` / `ApiKeyService`, `ApiKeySecrets`, `AccountBalanceRules`; `IBankTransactionService`, `ITransactionMatchService`, `TransactionMatchRules`; `IFeedbackService` / `FeedbackService`, `FeedbackGuard`; `ISpendReviewService` / `SpendReviewService`, `SpendReviewRules`, `ReviewWindowRules` |
| Persistence | `ApiKeyRepository`, `ApiKeyUserLookup`, migrations `AddApiKeys` then `AddApiKeyWorkspaceScope`; `BankTransactions`, `TransactionMatches`, `ExpenseAmountHistories`, migration `AddBankTransactionMatching`; `FeedbackItems`, migration `AddFeedbackItems`; `SpendReviewDismissals`, migration `AddSpendReviewDismissals` |
| HTTP | `BudgetApp.Web/Api/` (handler, middleware, filters) and `BudgetApp.Web/Api/V1/` (routes, models). Onboarding: `OnboardingCatalog`, `OnboardingDocumentBuilder`, `OnboardingEndpoints`, `ApiVersionInfo`, `ApiDocsVersionMiddleware`. Feedback: `FeedbackEndpoints`. Spend review: `SpendReviewEndpoints`. `ApiKeyPageCopy` is the source of the API Keys page labels quoted by onboarding. |
| UI | `/api-keys` (`Components/Pages/ApiKeys.razor`). Nav link for every signed-in user. Admins pick any workspace; owners manage their own; members cannot create or revoke. `/admin/feedback` (`AdminFeedback.razor`) is system-admin only (`AppPolicies.SystemAdmin` plus the in-page check). The nav link is inside the same system-admin block as `/admin/users`. |
| Tests | `BudgetApp.Tests/Api/` via `WebApplicationFactory`. Environment `Testing` + `Testing:UseInMemory` + a unique `Testing:DatabaseName` per factory. |

Not in the API: import/export, pantry, user administration, and feedback status changes (`/admin/feedback`). An MCP server is not shipped; `docs/API.md` sketches the tool-to-route map.

## Database

- **Provider**: PostgreSQL 14 only, via Entity Framework Core 9 (`Npgsql.EntityFrameworkCore.PostgreSQL`). There is no second provider and no provider-detection branch.
- **Connection String**: always from the stack's env file, e.g. `Host=budget-staging-db;Port=5432;Database=budgetapp;Username=budgetapp;Password=...`. `Host=` must equal the stack's db container name. Missing/blank → `Program.cs` throws at startup.
- **Context**: `BudgetDbContext` in BudgetApp.Infrastructure/Data
- **Design-time**: `BudgetDbContextFactory` (`IDesignTimeDbContextFactory`) supplies a dummy localhost Npgsql connection so `dotnet ef migrations add` works offline. EF only reads the model; it never opens that connection.

### Migrations

**Migrations are the only way schema reaches a database.** Each app container runs
`context.Database.Migrate()` on startup, so **`make staging-restart` IS the migrate step** — there
is no `make migrate` target and you never run `dotnet ef database update` by hand.

`Program.cs` deliberately does **not** wrap `Migrate()` in a try/catch with an `EnsureCreated()`
fallback. That pattern used to exist and actively hid failures: `EnsureCreated()` silently no-ops on
a database that already has tables, so a broken migration looked like a clean startup while new
tables never appeared. Migration problems must stop the app.

**Startup also guards the "legacy database" case**: if a database has tables but no
`__EFMigrationsHistory`, it predates the migration chain and cannot be migrated safely (EF would try
to `CREATE TABLE` over live data). `Program.cs` detects this and throws with the exact baseline SQL
rather than failing cryptically.

**Baselining an existing database** (one-time, per database):
```sql
CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    "MigrationId" character varying(150) NOT NULL,
    "ProductVersion" character varying(32) NOT NULL,
    CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId"));
INSERT INTO "__EFMigrationsHistory" VALUES ('20260802190959_InitialCreate', '9.0.8')
ON CONFLICT DO NOTHING;
```
Run it with `make staging-psql` / `make prod-psql`, then restart the stack so later migrations apply
normally. `InitialCreate` describes exactly the 19-table schema that existed before the pantry
feature, so recording it as applied is accurate — the database really does already have it.

**Migration chain** (`BudgetApp.Infrastructure/Migrations/`):
| Migration | Contents |
|---|---|
| `InitialCreate` | The full pre-pantry schema — 19 tables (accounts/TPT, categories, recurring items, plan overlay, legacy Plaid tables). |
| `AddPantryAndRecipes` | `HouseholdMembers`, `PantryItems`, `Recipes`, `RecipeIngredients`. |
| `AddWorkspacesAndIdentity` | Workspaces, ASP.NET Identity, `WorkspaceId` on tenant tables. |
| `AddApiKeys` | `ApiKeys` only (`KeyHash` unique, FK to `AspNetUsers` cascade). Additive: no changes to existing tables. `Down` drops `ApiKeys`. |
| `AddApiKeyWorkspaceScope` | Adds nullable `ApiKeys.WorkspaceId` and `CreatedByUserId`, backfills `CreatedByUserId` from `UserId` and `WorkspaceId` from that user's `AspNetUsers.WorkspaceId`, deletes `ApiKeys` rows that still have no workspace, then makes `WorkspaceId` required (index + restrict FK to `Workspaces`). Keeps `UserId` and its cascade. Additive on top of `AddApiKeys`. `CreatedByUserId` stays nullable and has no FK. |
| `AddBankTransactionMatching` | Adds `Expenses.AmountPolicy` (`character varying(20)`, not null, default `Unset`) and nullable `Expenses.MatchAlias` (max 200). Creates `BankTransactions`, `TransactionMatches`, and `ExpenseAmountHistories` plus indexes. Unique `(WorkspaceId, ProviderTxnId)`. Filtered unique indexes allow one Applied/Proposed match per transaction and per occurrence. Account FK is SetNull. Match → bank transaction is Restrict. Match → exception is SetNull. History → expense is Cascade. `Up` does not drop or alter existing columns. |
| `AddFeedbackItems` | Creates `FeedbackItems` only, plus `WorkspaceId` index, `(WorkspaceId, CreatedUtc)` index, and a restrict FK to `Workspaces`. Enums are strings (`Type`, `Source`, `Severity`, `Status`). `Status` defaults to `New`. `SubmittedByUserId` and `ApiKeyId` have no FK. `Up` does not drop or alter existing tables. `Down` drops `FeedbackItems`. |
| `AddSpendReviewDismissals` | Creates `SpendReviewDismissals` only. Unique `(WorkspaceId, Kind, TargetKey)`. `SnoozeUntil` null is a permanent dismiss. Restrict FK to `Workspaces`. `Up` does not drop or alter existing tables. `Down` drops `SpendReviewDismissals`. |
| `AddAccountInterestAccrual` | Adds nullable `Apy` (`numeric(7,4)`) and `InterestPostingDay` to `CheckingAccounts` and `SavingsAccounts`; `AccruesInterest` (bool, not null, default false), nullable `Apr` (`numeric(7,4)`), `InterestPostingDay`, and `PromoAprEndDate` to `CreditCardAccounts`; the five matching nullable override columns on `AccountOverrides`. Additive only. `Down` drops those columns. |
| `WidenLoanInterestMethod` | Widens `LoanAccounts.InterestMethod` from `varchar(20)` to `varchar(32)` so `DailySimpleBusinessDay` fits. Metadata-only in PostgreSQL, no rewrite, no data change. `Down` narrows it back (fails if a longer value is stored). |
| `AddOccurrenceDateOverride` | Adds nullable `RecurringItemExceptions.DateOverride` (`timestamp with time zone`). Additive only; existing rows keep their meaning (both overrides null is still a skip). `Down` drops the column. |

> **History note.** The chain was rebuilt from scratch on 2026-08-02. Every prior migration had been
> scaffolded against SQLite and emitted SQLite type names (`TEXT`, `INTEGER`) plus
> `Sqlite:Autoincrement` annotations, which Npgsql ignores — so `Migrate()` had never once succeeded
> on PostgreSQL. Both stacks had silently been built by the `EnsureCreated()` fallback, which is why
> they worked at all and also why no schema change could ever reach them. Regenerating under Npgsql
> produces correct `integer` / `timestamp with time zone` / `numeric(18,2)` types and
> `NpgsqlValueGenerationStrategy.IdentityByDefaultColumn` identity columns. **Never scaffold a
> migration with a non-Npgsql provider active.**

### Entity Relationships (TPT with SetNull)

All core relationships use `DeleteBehavior.SetNull` for referential integrity:
- Accounts (base) have many Transactions
- Expenses have one PaymentAccount (nullable FK to Account)
- Expenses have one Category (required FK)
- Expenses have many Transactions
- Incomes have one DepositAccount (nullable FK to Account)
- Incomes have one Category (required FK)
- Incomes have many Transactions
- Transfers have FromAccount and ToAccount (both nullable FKs to Account)
- Transfers have one Category (required FK)
- Transfers have many Transactions
- Transactions reference Account, Expense, Income, and Transfer (all nullable FKs)
- Transactions have TransferPairedId (reference only, NO navigation property, NO cascade delete)

Legacy `PlaidItem`/`PlaidAccount`/`AccountPlaidMapping` tables (in `BudgetApp.Core/Entities/Plaid/`) are still mapped in `BudgetDbContext` only so the EF model and the prod tables stay unchanged (no dropping migration). Nothing reads or writes them. Do not add code that uses them, and do not drop them without an explicit, backed-up migration approved by Matthew.

## Domain Entities (TPT Inheritance)

**Account** (abstract base class): Common properties for all account types
- Properties: Id, Name, Balance, Description, IsActive, CreatedDate, UpdatedDate, Transactions
- Type is determined by the concrete class, not a property

**CreditCardAccount : Account**: Credit cards with payment tracking
- Additional: CreditLimit, CurrentBalance, PaymentDate, StatementDay, AutoPay, FixedRemaining, FlexibleRemaining, PaymentsPending, ProjectedBalance
- Calculated properties: AvailableCredit, DaysUntilPayment, DaysUntilStatement
- Interest (opt-in, plan-overlay fields): `AccruesInterest` (default false), `Apr` (percent), `InterestPostingDay` (1–31; null = `StatementDay`, else month-end), `PromoAprEndDate` ($0 through that date inclusive). See **Account Interest Accrual**.

**CheckingAccount : Account** / **SavingsAccount : Account**: both implement `IInterestBearingDeposit` (`Apy` percent, `InterestPostingDay` 1–31, null = month-end). Plan-overlay fields.

## Account Interest Accrual

`BudgetApp.Core/Common/InterestAccrualCalculator.cs` is the only interest math for deposits and cards (loans keep `LoanAmortizationCalculator`). Rates are percent like `LoanAccount.InterestRate` and validated 0–100; posting days 1–31, clamped to month-end (`PostingDate`).

- **Deposit (APY):** daily rate `(1+apy/100)^(1/365)-1` (Math.Pow, then decimal). Each day's closing balance, if positive, accrues `(balance + unposted) × rate` — daily compounding inside the cycle, so 365 days compound to the APY ($10,000 @ 4.00% ≈ $400.01 with monthly postings). Zero/negative balance earns nothing.
- **Card (APR):** only when `AccruesInterest` and `Apr > 0`. Daily `debt × apr/100/365` on positive closing debt, simple within the cycle. Promo days (≤ `PromoAprEndDate`) accrue 0. $5,000 @ 24.99% for 30 days = $102.70.
- **Posting:** unposted total rounded to 2dp `AwayFromZero`, added to the balance (card: debt), reset. Posted card interest compounds into later cycles.

`ProjectionService.GenerateProjectedTransactionsInMemory` runs one `InterestAccumulator` per account inside its chronological walk. Accrual starts at UTC today. Before each transaction it closes every earlier day; after each transaction (dated today or later, not `StatementClose`) it applies the amount (card: `-amount` to debt). Posting is the last event of its day (`SameDayOrder`: StatementClose, items, Interest). A posting emits a `Transaction` with type `Interest` (`Interest earned` / `Interest charge`), updates the card debt state so later dynamic transfers pay it, and on the statement day is added to that statement balance. Interest rows are not skippable or lockable. `AccountProjectionSummary` adds `ProjectedInterestEarned` / `ProjectedInterestCharged`; projected balances and overdraft flags include interest. Accounts with no APY / not opted in project exactly as before.

UI: Accounts create/edit modal shows APY + posting day for checking/savings, and an "Accrues interest" switch revealing APR, posting day, and promo end for cards. Name cells show an `x% APY` / `x% APR` badge. AllProjections colors Interest rows.

API: `AccountWriteRequest` / `AccountResponse` carry `apy`, `accruesInterest`, `apr`, `interestPostingDay`, `promoAprEndDate` (+ `effectiveInterestPostingDay` on the response). PUT keeps omitted interest fields; PATCH null clears (`accruesInterest: null` is 400). Wrong-type fields are 400. Docs version `2026-12-21.5` (current: `2026-12-29.1`, transfer and analysis responses include `resolvedNextAmount` and `resolvedNextDate` for dynamic card payments while stored `amount` stays the placeholder; `2026-12-27.2`, agents prompt users to connect financial accounts in the agent's connector, watch for untracked credit cards, and coach statement-balance versus carried-debt payoff; `2026-12-27.1` required agents to always submit a feedback message when something goes wrong or they find a bug; `2026-12-26.2` was card-payment transfer math: dynamic floor at $0, fixed paydown capped at remaining debt, `useDynamicAmount` needs a card; `2026-12-26.1` was Analysis including loan payments and dropping ended items; `2026-12-25.1` was the `DailySimple365` loan interest method; `2026-12-21.8` was expense and income occurrence locks).

**LoanAccount : Account**: Principal, payment, and amortization inputs
- `LoanBalance` (principal owed), `MonthlyPayment`, `InterestRate` (annual percent), `PaymentDay` (1–31), `PaymentAccountId`
- `OriginalAmount` and `StartDate` are optional. They drive percent paid off, the interest-this-year estimate, past schedule rows, and the balance-drift warning. They are not plan-overlay fields.
- `FirstPaymentDate` and `MaturityDate` are optional and are not plan-overlay fields. A blank first payment is the payment day at least one full month after `StartDate`. `MaturityDate` ends the schedule: the payment on that date is remaining principal plus that period's interest.
- `AccruedInterest`, `BalanceAsOfDate`, and `InterestMethod` (`Monthly`, `DailySimple`, `DailySimple365`, or `DailySimpleBusinessDay`; null means Monthly) are optional. They are not plan-overlay fields. `DailySimple` and `DailySimpleBusinessDay` use actual/actual. `DailySimple365` uses days / 365. `LoanAmortizationCalculator.DayCountFraction(from, to, interestMethod)` is the one place a span becomes a year fraction; `PeriodInterest`, `DescribeAccrual`, and `PrincipalFromPayoff` all call it, and every caller passes the loan's method, so schedules, projections, accrual estimates, and the payoff back-out agree. A Monthly or null loan's payoff back-out stays actual/actual. Payoff is principal plus accrued interest. The accrual estimate and the payoff back-out use that same day count.
- `Balance` is `-LoanBalance` (`AccountBalanceRules`)

**Expense**: Recurring expenses with frequency and account linkage
- Linked to payment account via `PaymentAccountId` (nullable FK to Account)
- Frequency: Monthly/Weekly/Yearly/Quarterly/Biweekly (base unit) + optional `FrequencyInterval` multiplier (see **Recurrence Frequency & Custom Intervals**)
- Auto-calculated next due dates via `CalculateNextDueDate()`

**Income**: Recurring income sources with frequency and account linkage
- Linked to deposit account via `DepositAccountId` (nullable FK to Account)
- Frequency: Monthly/Weekly/Yearly/Quarterly/Biweekly (base unit) + optional `FrequencyInterval` multiplier
- Auto-calculated next due dates via `CalculateNextDueDate()`

**Transfer**: Recurring transfers between accounts
- Has `FromAccountId` and `ToAccountId` (both nullable FKs to Account)
- Used for credit card payments, savings transfers, etc.
- Frequency: Monthly/Weekly/Yearly/Quarterly/Biweekly (base unit) + optional `FrequencyInterval` multiplier
- Auto-calculated next due dates via `CalculateNextDueDate()`
- Generates TWO independent transactions (one debit, one credit) linked via `TransferPairedId`
- **Dynamic Amount Calculation**: Supports dynamic payment amounts via `UseDynamicAmount` flag
  - `DynamicAmountType`: "CurrentBalance" or "StatementBalance"
  - For credit cards: calculates payment based on projected balance at payment date, floored at `$0` (a card in credit never reverses the payment)
  - `UseDynamicAmount` requires `ToAccountId` to be a `CreditCardAccount`: `TransferService` create/update throws `InvalidOperationException` (`TransferRules.DynamicAmountRequiresCreditCardMessage`), API v1 returns a 400 validation error on `ToAccountId`, and `Transfers.razor` disables the checkbox unless the To account is a card
  - UI grouping only (same `Transfer` rows, no schema change): `Transfers.razor` splits **Bank Transfers** (`ToAccount` is not a card) from **Credit Card Payments** (`ToAccount` is a `CreditCardAccount`). Card-payment rows show a payment-mode badge (`Statement Balance` / `Current Balance` from `DynamicAmountType`, or `Fixed Paydown $X.XX`) and link the card name to `/accounts/{id}`. `AccountDetail.razor` on a credit card lists those same transfers as **Auto-Payment**, with add/edit (To account locked to the card), activate/deactivate, and delete. Shared form: `TransferEditorModal`. Classification: `TransferRules.IsCreditCardPayment`. Labels: `TransferPaymentDisplay`.
- **Fixed card paydown cap**: a non-dynamic transfer whose `ToAccountId` is a `CreditCardAccount` pays `min(Amount, max(0, running debt))` in the projection walk, on both sides, so it stops at `$0` debt and the final payment is partial. A side with an `AmountOverride` lock keeps the locked amount. Transfers into other account types are not capped.
  - Uses timeline-based calculation to prevent exponential growth with multiple dynamic transfers
  - Calculation methodology (see **Dynamic Transfer Calculation Logic** below)
- **Per-Side Amount Lock**: Each side of a transfer occurrence can be locked at a confirmed amount
  - Locks are stored as `RecurringItemException` rows with `AmountOverride` set
  - Locked side bypasses dynamic recalculation; unlocked paired side still calculates from running balances
  - Locked amounts flow into the credit-card debt/statement timeline simulation
  - See **Per-Side Amount Lock for Transfer Occurrences** below

**RecurringItemException**: Tracks per-occurrence overrides for recurring items
- `ItemType` ("Expense" / "Income" / "Transfer" / "Loan") + `ItemId` + `SkipDate` identify the occurrence. `SkipDate` is always the **scheduled** day, even when a lock moves the payment day
- `AccountId` (nullable): for transfers, identifies which side (FromAccountId / ToAccountId / null = both). Expense and Income exceptions are written with null; lookups for them ignore `AccountId` so older rows that carry one still match
- `AmountOverride` (decimal?): lock the occurrence at this amount
- `DateOverride` (DateTime?, UTC date at 00:00 like `SkipDate`; Expense and Income only): lock the occurrence onto this payment day
- `IsSkip` / `IsLock` (computed, EF-ignored): both overrides null = skip; either set = lock
- `IsActive`: soft-delete flag — deactivated rows are ignored
- `BudgetPlanId`: plan-scoped, so locks/skips are isolated per plan

**Transaction**: Financial transactions linked to accounts and recurring items
- Single `AccountId` FK handles all account types (checking, savings, credit cards, loans)
- Links to one of: Expense, Income, or Transfer via nullable FKs (`ExpenseId`, `IncomeId`, `TransferId`)
- `TransferPairedId` links the two sides of a transfer transaction (reference only, no cascade delete)
- This allows independent deletion of each side of a transfer for handling pending transactions

**Category**: Categorizes expenses, incomes, and transfers
- Properties: Id, Name, Type (Expense/Income/Transfer/General), Description, Color, IsActive, CreatedDate, UpdatedDate
- Required FK on all recurring items (Expense, Income, Transfer)

## Recurrence Frequency & Custom Intervals

Expense/Income/Transfer each store a base `Frequency` string (Monthly/Weekly/Yearly/Quarterly/Biweekly; empty = one-time) **plus** a nullable `int? FrequencyInterval` multiplier. The interval lets users express cadences like "every 3 weeks" (autoship) without new frequency strings:
- `Frequency="Weekly"`, `FrequencyInterval=3` → every 21 days
- `Frequency="Monthly"`, `FrequencyInterval=2` → every 2 months
- `FrequencyInterval` null or `1` = the base frequency unchanged (fully backward compatible — no migration of existing rows)
- Biweekly/Quarterly remain convenience presets (== Weekly×2 / Monthly×3)

**Single source of truth**: `BudgetApp.Core/Common/RecurrenceCalculator.cs` (static). All frequency math goes through it:
- `NextOccurrence(date, frequency, interval)` — advances one occurrence; unknown frequency defaults to monthly. Used by entity `CalculateNextDueDate()` (all three entities) and `ProjectionService.CalculateOccurrenceDates`/occurrence stepping.
- `NormalizeToMonthly(amount, frequency, interval)` — interval-aware monthly-equivalent for `BudgetAnalysisService.NormalizeToMonthly` (an every-N item contributes 1/N as often). Recognizes daily/weekly/biweekly/monthly/quarterly/semiannually/yearly/annually.
- `NormalizeInterval(interval)` — clamps null/non-positive to 1.

This helper reconciled three previously-divergent frequency switches (the entity method didn't know daily/semiannually; the projection default was monthly; analysis handled a subset).

**Storage / overlay plumbing** (add the field anywhere Frequency is handled):
- `FrequencyInterval` mirrored (nullable) on `ExpenseOverride`/`IncomeOverride`/`TransferOverride`; threaded through `PlanOverlayService` merge/clone, the `*Service` diff (`UpsertOverrideAsync`) + direct-write (`ApplyFieldsToEntity`), and `BudgetPlanService` clone/apply. Treated like `EndDate` (respects null-override).
- Repository "total monthly" fast-paths (`ExpenseRepository`/`IncomeRepository`) additionally require `FrequencyInterval == null || == 1` so an every-N-months item isn't counted as monthly.
- Migration `20260723_AddFrequencyInterval` adds the six nullable columns.

**UI** (`Expenses.razor`/`Incomes.razor`/`Transfers.razor`): the Frequency `<select>` keeps the presets and adds a **"Custom…"** option (bound via an `XxxFrequencySelect` property, not directly to `Frequency`). Selecting Custom reveals an "Every [N] [Days/Weeks/Months/Years]" input group. `customFrequency` flag drives visibility; `NormalizeEditingFrequency()` clears the interval for presets / clamps it for custom before save. Row badges render via `BudgetApp.Web/Helpers/FrequencyDisplay.Describe(frequency, interval)` → e.g. "Every 3 weeks". (Also fixed: the Expenses dropdown was previously missing "Biweekly".)

## Duplicate Recurring Items

`Expenses.razor`/`Incomes.razor`/`Transfers.razor` have a **Duplicate** action (copy icon) next to Edit/Delete. `DataTableTemplates.ActionButtons<T>` takes an optional `Action<T>? onDuplicate` and renders the third button only when supplied. Each page's `ShowDuplicateXxxModal` mirrors `ShowEditXxxModal` but leaves `Id = 0` (so the existing Save path routes to `CreateXxxAsync`) and prefixes the name with "Copy of ". The modal opens as an "Add" form pre-filled with the source's fields (including `FrequencyInterval`, `AmountPolicy`, and `MatchAlias`). No service/interface changes — `CreateXxxAsync` already sets `BudgetPlanId` from plan context, so a duplicate lands in the active plan.

## Dynamic Transfer Calculation Logic

### Overview

Dynamic transfers calculate payment amounts based on projected account balances at the payment date, rather than using a fixed amount. This is commonly used for credit card payments where you want to pay either the current balance or statement balance.

### Problem Solved

**Dynamic Transfer Amount Calculation**: When multiple dynamic transfers target the same credit card (e.g., statement balance payment on 15th, current balance payment on 25th), the projection system uses a timeline-based approach to prevent exponential growth.

#### How Dynamic Amounts Work (`ProjectionService.cs`)

**`CalculateProjectedDebtAtDate()`** - Simple balance projection
- Starts with current `creditCard.CurrentBalance` from database
- Applies all prior in-memory projected transactions chronologically
- Returns projected debt at the target date
- File location: [ProjectionService.cs:456-472](BudgetApp.Application/Services/ProjectionService.cs:456-472)

**`CalculateProjectedStatementBalanceAtDate()`** - Timeline-based calculation
- Builds timeline of projected transactions + statement close events
- Processes timeline chronologically, updating running balances
- Handles statement closures (snapshot debt as new statement balance)
- Handles payments (reduce both debt and statement balance)
- Returns projected statement balance at the target date
- File location: [ProjectionService.cs:477-532](BudgetApp.Application/Services/ProjectionService.cs:477-532)

### Example Scenario

**Setup:**
- Credit card: CurrentBalance = $1000, StatementBalance = $1000, StatementDay = 1
- Transfer A: Pay "StatementBalance" on 15th of month (monthly)
- Transfer B: Pay "CurrentBalance" on 25th of month (monthly)

**Projection Timeline for Jan 25 (Transfer B) payment:**
1. Event: Jan 1 - Statement close (snapshot: StatementBalance = CurrentBalance)
2. Event: Jan 15 - Transfer A payment (+$1000)
   - Running debt: $1000 - $1000 = $0
   - Running statement balance: $1000 - $1000 = $0
3. Calculate Jan 25 payment: CurrentBalance = $0

**Result:** Transfer B correctly calculates $0 (card is paid off), not $1000+ (exponential growth)

### Critical Implementation Details

1. **In-memory only**: All projections calculated on-the-fly, nothing persisted
2. **Start from current balances**: Always begin with live balances from database (reported by the agent through the API)
3. **Process ALL prior events**: Include ALL projected transactions for the timeline
4. **Chronological processing**: Statement closes BEFORE transactions on the same day
5. **Multiple transfers**: Each transfer sees all prior transfers' payments in its calculation

## Per-Side Amount Lock for Transfer Occurrences

### Problem

Credit card payment transfers project two sides — a debit on the funding account and a credit on the credit card — that share the same amount. In reality, the two postings can lag 5–7 days, and sometimes the actual amount on one side differs from the dynamic projection (partial payments, fees, statement vs final). Skipping a side hides it entirely; locking lets the user keep the side projected at a confirmed amount that won't shift when balances change.

### Mechanism

Locks reuse the `RecurringItemException` table. An exception with `AmountOverride` set means "use this amount" instead of "skip." See **RecurringItemException** entity above.

| `IsActive` | `AmountOverride` | `DateOverride` | Meaning |
|---|---|---|---|
| true | null | null | Skip the occurrence on this side (existing behavior) |
| true | $X | null | Lock the occurrence on this side at $X |
| true | any | date | Expense/Income only: lock onto that payment day (and $X when set) |
| false | * | * | Soft-deleted (ignored) |

Lock and skip are mutually exclusive on the same `(item, date, accountId)` tuple. `SkipProjectedItemAsync` and `LockProjectedAmountAsync` automatically convert between the two if a prior exception exists.

### Projection Behavior (`ProjectionService.GenerateProjectedTransactionsInMemory`)

When generating each transfer occurrence:
- Locked side (`AmountOverride != null`) is emitted with that exact amount, signed for debit/credit. It is treated as static even if the parent transfer is dynamic.
- Unlocked side either uses `transfer.Amount` (static) or a $0 placeholder (dynamic).
- Skipped side is suppressed.

When the dynamic-recalc pass calculates an amount for one side, it only mirrors to the paired side if the paired side is still a $0 placeholder. A locked paired side keeps its locked amount.

Locked amounts flow into the credit-card running debt/statement simulation: e.g., locking the CC payment at $950 (instead of dynamic $1000) leaves $50 of debt that the next month's dynamic transfer correctly picks up.

### Service API

```csharp
Task LockProjectedAmountAsync(string itemType, int itemId, DateTime occurrenceDate, int? accountId, decimal? amount, string? reason = null, DateTime? dateOverride = null);
Task UnlockProjectedAmountAsync(string itemType, int itemId, DateTime occurrenceDate, int? accountId);
```

Both methods are plan-scoped via `IPlanContextService.ActivePlanId`. Transfer and Loan locks throw `ArgumentException` without `accountId` or with a `dateOverride`; every lock needs `amount`, `dateOverride`, or both. Skipping a lock clears both overrides.

## Expense and Income Occurrence Locks

One expense or income occurrence can be locked to its actual amount and/or actual payment day (a phone bill once the statement arrives) without changing the recurring item. `BudgetApp.Core/Common/OccurrenceOverrides.Resolve` is the single reader, used by `ProjectionService` and `TransactionMatchService`:

- Scheduled days come from `RecurrenceCalculator.OccurrenceDates` over the window; a lock whose `DateOverride` falls in the window adds its scheduled day even when that day is outside the window (it must still be a real occurrence of the item).
- A skip on the day wins. Otherwise a lock sets the payment day to `DateOverride ?? scheduled` and the amount to `AmountOverride ?? item amount`. The payment day decides whether the occurrence is in the window at all, so a lock moved before `today - 7` or past the horizon drops out.
- The projection emits the transaction on the payment day with in-memory `Transaction.ScheduledDate` set when moved. The 7-day past-due buffer, `EffectiveDate`, the walk order, card debt, dynamic payments, interest, summaries, `/balance`, `/overdraft`, `/forecast/overdrafts`, cash flow, and upcoming bills all read that one transaction, so they agree to the cent. Example: scheduled Dec 19 moved to Dec 24 is upcoming on Dec 24; scheduled Dec 25 moved to Dec 19 (today Dec 22) is past due with `EffectiveDate` today.
- Bank matches key on the scheduled day, so a moved occurrence's match also excludes it.

`ProjectionItem` adds `OriginalDate` (scheduled day when a lock moved the row, else null) and computed `OccurrenceDate` (`OriginalDate ?? Date`), which is what skip, unskip, lock, and unlock must receive. Locked expense and income rows have `IsLocked` and `LockedAmount` (the amount in effect). Migration `AddOccurrenceDateOverride` adds the nullable column. `BudgetPlanService` clone copies it.

### UI

`AccountDetail.razor` shows a lock icon button next to the existing skip button on Expense, Income, Transfer, and Loan rows. Expense and Income lock modals also edit the payment date (sent as `dateOverride` only when it differs from the scheduled day); moved rows show a "moved from MM/dd" badge, and Skip, Lock, and Unlock always send `OccurrenceDate`. Clicking it opens a modal pre-filled with the row's currently-projected amount (one-click freeze) which the user can edit before confirming. Locked rows display `bi-lock-fill` and a badge in the Amount column; an unlock button appears for already-locked rows. `ProjectionItem.IsLocked` and `ProjectionItem.LockedAmount` are populated by the projection mapper.

## Pantry Tracking & Depletion Projection

Groceries are the one genuinely variable line in the budget and were modelled as a single static
`Expense`. This feature tracks what's physically in the pantry, projects **when each item runs out**,
and (in later phases) will drive the grocery expense's projected amount from planned consumption.

**Status**: Phase 1 complete (pantry, recipes, prices, depletion projection). Phase 2 (meal schedule
+ grocery list) and Phase 3 (budget forecast → `ProjectionService`) are designed but not built.

**UI is currently hidden.** Nav links and `@page` routes for `/pantry`, `/recipes`, and `/household`
are unregistered (those URLs 404). Tables, services, and tests stay so the feature can come back
on a branch.

### The depletion model — decay from last count

**`PantryItem.QuantityOnHand` is a snapshot taken at `LastCountedDate`, not a live number.** It
behaves exactly like `Account.Balance`: a synced figure that projections decay forward on demand.

```
onHand(t)  = QuantityOnHand - dailyRate * (t - LastCountedDate).Days - recipeDemand(LastCountedDate, t]
runOutDate = first t where onHand(t) <= DepletionEpsilon
```

Nothing is persisted, no background job runs, nothing is pre-generated — consistent with the app's
projection-only philosophy and structurally identical to `GetNextOverdraftDateAsync`. **Cooking never
decrements stored quantities**: real consumption never matches a recipe exactly, so persisted
decrements would drift negative, and a confidently-wrong pantry number would silently suppress
purchases forever. Instead the error is bounded by time-since-count and resets on every recount.

`QuantityOnHand` is written by exactly two operations, both of which re-stamp `LastCountedDate`:
`PantryService.RecountAsync` (physical count) and `AddStockAsync` (after shopping). `AddStockAsync`
decays the old snapshot to the purchase date *before* adding, so restocking on top of a stale count
can't re-inflate stock that was already consumed, and clamps at zero so a negative projection isn't
carried forward as debt.

**Two demand sources** feed depletion, and both are summed:
- **Standing consumption** — `ConsumptionQuantity` + `ConsumptionFrequency` + `ConsumptionInterval` on the item. For packaged things consumed on a schedule regardless of meals (protein shakes 6×/week, electrolyte packets, soda 2×/day). This is what makes run-out dates useful without any meal plan.
- **Dated recipe demand** — supplied by the caller as `IReadOnlyDictionary<DateTime, decimal>`. Phase 1 passes none; Phase 2 supplies the meal plan's pull.

### Units: one tracking unit + a pack-size scalar

There is deliberately **no unit-conversion engine**. `PantryItem.Unit` is the single tracking unit and
`RecipeIngredient.Quantity` is *always* expressed in it (the recipe editor renders the unit as a
read-only label sourced from the pantry item). `PurchasePackSize` says how many units are in one
purchasable pack, so `UnitPrice => EstimatedPrice / PurchasePackSize`. The one real conversion ("how
many cups in a 5 lb bag?") is answered **once per pantry item**, not once per recipe line.
`PurchasePackSize = 1` is the default, so "unit = box, pack = 1, price = $29.99" is a valid coarse
starting point.

Two flags keep the model honest: `IsStaple` ("assume always on hand" — salt, oil, spices; excluded
from projection entirely, which collapses the accuracy problem to the ~20 items that matter) and
`SoldByWholePackOnly` (false for by-weight items, so shortfalls aren't ceiling-rounded and don't
systematically over-forecast).

`IsStaple` and a non-null `ConsumptionQuantity` are contradictory and rejected by the service rather
than silently letting one win.

### Core calculators (pure statics, no EF, no async)

- **`BudgetApp.Core/Common/PantryDepletionCalculator.cs`** — `ProjectQuantityAt`, `CalculateRunOutDate`, `CalculateDemandInWindow` (half-open `[start, end)` so consecutive windows tile without double-counting), `IsCountStale`. Never extrapolates backwards; an already-empty item runs out "now", not retroactively; an item nothing consumes returns a null run-out rather than a fabricated date.
  - **`DepletionEpsilon = 0.0005m`**: rates like "1 every 2 weeks" are `1/14`, which `decimal` can't represent exactly, so `rate × 56 days` lands a hair under 4 and a run-out slips a day — and whether it does depends on which way `decimal` rounded in the 28th digit. Quantities are `numeric(18,3)`, so residue this small isn't real stock.
- **`BudgetApp.Core/Common/RecipeCostCalculator.cs`** — `CalculateTotalCost`, `CalculateCostPerServing`, `CalculateCostForServings`, `CalculateQuantityNeeded`. Excludes optional and inactive lines; sums duplicate lines for the same item; degrades to an understated cost rather than throwing on a partially-hydrated graph.
- **`BudgetApp.Core/Common/AccountListOrdering.cs`** — site-wide account list order. Active accounts first, then type rank Checking, Savings, HSA, Brokerage, Credit Card, Loan, Other. HSA and Brokerage are name matches on checking/savings. Within a group the default sort is display balance descending (card debt and loan principal for those types), then name. `AccountService.GetAllAccountsAsync` and `GetActiveAccountsAsync` return that order so dropdowns stay consistent.
- **`RecurrenceCalculator.NormalizeToDaily`** (new) — consumption rates route through the existing frequency helper. It divides by exact period lengths rather than round-tripping through `NormalizeToMonthly`, because 7-per-week must be exactly `1.0`/day; the 52-weeks-per-year approximation (364 days) is off by 0.3%, invisible in a budget total but enough to shift a run-out date by a day.

### Entities

Not plan-scoped: no `BudgetPlanId`, no query filter, no override table — same treatment as
`BudgetPlan`/`Transaction`/`BankTransaction`. They model real-world state, not budget what-ifs.
Consequence: **every plan shares one pantry**, which each page states explicitly when a plan is active.

- **`PantryItem`** — `Name` (unique, case-insensitive), `Unit`, `StoreSection`, `QuantityOnHand`, `LastCountedDate`, `PurchasePackSize` (> 0), `EstimatedPrice`, `SoldByWholePackOnly`, `IsStaple`, `ConsumptionQuantity`/`ConsumptionFrequency`/`ConsumptionInterval`, `Notes`. Computed + `Ignore()`d: `UnitPrice`, `DailyConsumptionRate`, `EffectiveCountDate` (falls back `LastCountedDate ?? UpdatedDate ?? CreatedDate`).
- **`Recipe`** — `Name` (unique), `EnteredForServings` (> 0), `PrepMinutes`, `CookMinutes`. Quantities are stored **as entered** for that serving count, not pre-divided per serving, because nobody writes recipes per-serving; scaling is `Quantity * (target / EnteredForServings)`.
- **`RecipeIngredient`** — `RecipeId`, `PantryItemId`, `Quantity`, `IsOptional` (the escape hatch for "to taste" items that don't scale linearly — excluded from cost and needs), `SortOrder`. **No unique index on `(RecipeId, PantryItemId)`** — "1 cup flour for the dough plus 2 tbsp for dusting" is a legitimate two-line recipe.
- **`HouseholdMember`** — `Name` (unique), `DefaultServings` (zero allowed: a guest who's present but not eating), `Notes`.

Delete behavior: `Recipe → RecipeIngredient` **Cascade**; `PantryItem → RecipeIngredient` **Restrict**
(paired with `CanDeletePantryItemAsync`/`GetUsageCountAsync`, mirroring `CategoryService`, so deleting
an in-use item can't silently gut a recipe).

### Services

`IPantryService`, `IRecipeService`, `IHouseholdService`, `IPantryProjectionService` — all take
`IUnitOfWork` only (not plan-scoped, so no `IPlanContextService`). Registered `AddTransient` in
`Program.cs` for lifetime consistency with the other services.

`IPantryProjectionService` returns `PantryDepletionSummary` (`BudgetApp.Application/DTOs/PantryDepletionDto.cs`),
deliberately shaped like `AccountProjectionSummary` — "runs out" is to a pantry item what
"overdrafts" is to an account. It exposes both `CountedQuantity` (raw stored) and
`ProjectedQuantityNow` (decayed); **the UI must show the projected one**. `IsStale` (> 30 days since
count) drives a badge so a decayed-to-zero number reads as an assumption, not a fact.

### UI

- **`/pantry`** — `DataTable` grouped by `StoreSection`, `StateKey = "tableState_pantry"`. Default sort is soonest-run-out-first. "Runs out" column mirrors the accounts overdraft column (badge: `danger` ≤ 3 days, `warning` ≤ 7). Horizon selector (30/90/365). A **Recount** action (clipboard icon) pre-fills the current projected quantity so confirming an accurate estimate is one click. Banner lists items running out within 14 days.
- **`/recipes`** — card grid + modal with a repeating ingredient-row editor and a **live cost-per-serving readout** in the footer that updates as you type.
- **`/household`** — card/list-group layout (`Categories.razor` pattern), no `DataTable`.

### Testing

177 tests across `PantryDepletionCalculatorTests`, `RecipeCostCalculatorTests`, `PantryServiceTests`,
`RecipeServiceTests`, `HouseholdServiceTests`, `PantryProjectionServiceTests`, and
`Integration/PantryDepletionIntegrationTests`. The load-bearing assertion is that a count taken 14
days ago reports the **decayed** quantity, not the stored one — if that ever regresses, the whole
feature is lying.

## Common Development Commands

### Makefile Shortcuts

A `Makefile` is provided at the repo root for all common tasks. Prefer these over typing raw commands.

```bash
# ── Stacks ────────────────────────────────────────────────────
make up-all                          # Shared network + prod + staging + backup sidecar
make down-all                        # Stop budget stacks (homelab proxy stays up)

make staging-restart                 # Rebuild + restart STAGING (the usual dev loop)
make staging-up / staging-down / staging-logs
make prod-restart                    # Rebuild + restart PRODUCTION (deliberate only)
make prod-up / prod-down / prod-logs

make backup-up / backup-down / backup-logs
make backup-now                      # Dump prod to BACKUP_DIR immediately
make backup-restore FILE=foo.dump    # Restore dump into staging (type 'staging')
make backup-restore FILE=foo.dump TARGET=prod
make clean                           # Remove containers, volumes, images (DELETES BOTH DBs; host backups stay)

# ── Testing (in-process, EF InMemory - no Docker needed) ──────
make test                            # Run all tests
make test-verbose                    # Detailed output
make test-filter FILTER=ClassName    # Run tests matching a class or method name
make coverage                        # Run tests with coverage collection

# ── Database ──────────────────────────────────────────────────
make migrate-add NAME=MyMigration    # Scaffold a new EF migration
make staging-psql                    # psql shell on staging
make prod-psql                       # psql shell on production
make copy-prod-to-staging            # Overwrite staging DB with prod's data
make backup-now                      # pg_dump prod onto the host backup folder
make backup-restore FILE=foo.dump    # Restore a dump into staging (default) or TARGET=prod

# ── Solution ──────────────────────────────────────────────────
make build-solution                  # dotnet build BudgetApp.sln
make clean-solution                  # dotnet clean BudgetApp.sln
make help                            # Print all targets
```

**URLs**: staging http://staging.budget.local (or http://localhost:8091) · production
http://budget.local (or http://localhost:8090) · public https://athenity.ddns.net/budget.

**IMPORTANT**: The app is compiled *inside* the container, so any code change needs a rebuild.
Use `make staging-restart`, never `make staging-up` alone — the latter reuses the previously
built image. `make staging-restart` also applies any pending EF migrations on startup.

### The development loop

There is no way to run this app outside Docker. The loop is:

1. Write code.
2. `make test` — fast, in-process, no containers. Must be green.
3. `make staging-restart` — deploys to staging and applies migrations.
4. Exercise it at http://staging.budget.local. Check `make staging-logs` if something is off.
5. Only when you're satisfied: `make prod-restart`.

### Entity Framework Migrations

```bash
# Scaffold a new migration (uses BudgetDbContextFactory - no live DB needed)
make migrate-add NAME=AddSomething
# or:
dotnet ef migrations add AddSomething --project BudgetApp.Infrastructure --startup-project BudgetApp.Web

# Discard the most recent (unapplied) migration
dotnet ef migrations remove --project BudgetApp.Infrastructure --startup-project BudgetApp.Web
```

There is **no `dotnet ef database update` step** — migrations are applied automatically when the
container starts, so `make staging-restart` is how a migration reaches a database. See
**Migrations** under **Database** above for baselining and the SQLite history note.

### Testing

**IMPORTANT**: Run ALL tests after EVERY code change. Tests must pass before committing.

**Test Project**: `BudgetApp.Tests` uses xUnit, Moq, and EF Core InMemory provider for unit and integration testing.

**Two distinct kinds of verification — do both:**

| | Automated suite | Staging |
|---|---|---|
| Command | `make test` | `make staging-restart` |
| Database | EF Core InMemory | real PostgreSQL 14 |
| Needs Docker | No | Yes |
| Catches | logic, validation, edge cases | provider behavior, migrations, UI, DI wiring |

The InMemory provider does **not** enforce column types, precision, FK actions, or identity
generation, so a green suite is necessary but not sufficient. Anything touching schema, decimal
precision, `DateTime` UTC handling, or delete behavior must also be exercised on staging before it
counts as working.

**Testing Requirements**:
- **Code Coverage**: Minimum 99% code coverage required
- **Test Philosophy**: Tests should model real-world user behavior and follow actual user flows
- **Focus**: User experience - tests validate the application functions as users expect
- **Approach**: Input → Output → Path testing focusing on complete user scenarios

#### Running Tests

```bash
# Run all tests (REQUIRED after every change)
dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj

# Run tests with detailed output
dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj --verbosity normal

# Run specific test class
dotnet test --filter "FullyQualifiedName~ImportExportServiceTests"

# Run specific test method
dotnet test --filter "FullyQualifiedName~ImportExportServiceTests.RealExportFile_WithAllAccountTypes_ShouldImportSuccessfully"
```

#### Code Coverage

**CRITICAL**: Maintain >99% code coverage at all times.

```bash
# Install coverage tool (one time)
dotnet tool install --global dotnet-coverage

# Run tests with code coverage
dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj --collect:"XPlat Code Coverage"

# Generate coverage report (install reportgenerator first)
dotnet tool install --global dotnet-reportgenerator-globaltool

# After running tests with coverage, generate HTML report
reportgenerator -reports:"BudgetApp.Tests/TestResults/**/coverage.cobertura.xml" -targetdir:"coveragereport" -reporttypes:Html

# View coverage report (open in browser)
# Windows:
start coveragereport/index.html
# macOS:
open coveragereport/index.html
# Linux:
xdg-open coveragereport/index.html

# Generate coverage summary in terminal
dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj /p:CollectCoverage=true /p:CoverletOutputFormat=cobertura
```

**Coverage Metrics to Monitor**:
- Line Coverage: >99%
- Branch Coverage: >95%
- Method Coverage: 100%

#### Test Organization

**Unit Tests** (`BudgetApp.Tests/Unit/`): Test individual components in isolation
- Service layer tests (AccountService, TransactionService, etc.)
- Repository tests (mocked database)
- Business logic validation
- Edge case handling

**Integration Tests** (`BudgetApp.Tests/Integration/`): Test complete user flows
- `ImportExportIntegrationTests`: Full export→import→verify cycles
- `PostgreSQLCompatibilityTests`: Database-specific validation (DateTime UTC, FK constraints)
- End-to-end scenarios mimicking real user actions
- Multi-step operations with database interaction

#### Test Writing Guidelines

**User-Centric Testing**: All tests should model real user scenarios

```csharp
[Fact]
public async Task UserCreatesExpenseAndLinksToAccount_ShouldGenerateProjectedTransactions()
{
    // Arrange - User has an account and wants to add a recurring expense
    var account = await CreateCheckingAccount("Primary Checking", 1000m);
    var category = await CreateCategory("Housing");

    // Act - User creates monthly rent expense
    var expense = new Expense
    {
        Name = "Rent",
        Amount = 1500m,
        Frequency = "Monthly",
        PaymentAccountId = account.Id,
        CategoryId = category.Id,
        StartDate = new DateTime(2025, 1, 1)
    };
    await _expenseService.CreateExpenseAsync(expense);

    // User triggers transaction generation
    var transactionsCreated = await _transactionService.GenerateProjectedTransactionsAsync(90);

    // Assert - Verify user sees expected transactions for next 3 months
    Assert.True(transactionsCreated >= 3, "User should see at least 3 monthly rent transactions");

    var transactions = await _transactionService.GetTransactionsByExpenseIdAsync(expense.Id);
    Assert.All(transactions, t =>
    {
        Assert.Equal(-1500m, t.Amount); // Expense = negative
        Assert.Equal(account.Id, t.AccountId);
    });
}
```

**Key Testing Principles**:
1. **Arrange**: Set up user's initial state (accounts, categories, settings)
2. **Act**: Perform user action (create expense, import data, sync balance)
3. **Assert**: Verify application behaves as user expects

**Test Naming Convention**: `UserAction_Condition_ExpectedOutcome`
- `UserImportsData_WithMismatchedIds_ShouldRemapForeignKeys`
- `UserDeletesAccount_WithPendingTransactions_ShouldSetForeignKeysToNull`

**Real-World Scenarios to Test**:
- Complete user workflows (create account → add expense → view projection)
- Error handling (invalid input, network failures, database errors)
- Edge cases (null values, empty lists, concurrent operations)
- Data round-trips (import old export files, foreign-key remapping)
- Multi-user scenarios (if applicable)
- Performance (large datasets, complex calculations)

**Current Test Coverage**:
- ✅ Import/Export: JSON serialization/deserialization with TPT inheritance
- ✅ Account polymorphism: All account types (Checking, Savings, CreditCard, Loan)
- ✅ Foreign key remapping: CategoryId and AccountId remapping during import
- ✅ PostgreSQL compatibility: DateTime UTC handling, FK constraints
- ✅ Round-trip testing: Export→Import preserves all data
- ✅ Budget Plans: Plan CRUD, data copying with FK remapping, apply/archive, RecurringItemException ItemId remapping
- ✅ Budget Analysis: Monthly normalization for all frequencies, category type grouping, allocation percentages
- ✅ Plan Context: State management, plan switching, event notifications
- ✅ Projection Service: Recurring item-based projections, skip/unskip, account projections, cash flow
- ✅ Past-due look-back: `ProjectionLedgerConsistencyTests` and `ApiProjectionConsistencyTests` (unmatched expense, income, and both transfer sides as past-due rows on today; manual skip; applied, proposed, rejected, and undone matches; card statement-close boundary; dynamic payment includes a past-due charge; overdraft date never in the past; parity across rows, all-accounts rows, summaries, `/balance`, `/overdraft`, `/forecast/overdrafts`, and `/cash-flow`)
- ✅ Occurrence locks: `OccurrenceLockProjectionTests` (expense and income amount locks stay in the projection and leave the recurring item alone, date overrides out of and into the 7-day buffer, scheduled day outside the window moved in, moved past the horizon or before the look-back drops out, unlock restores, skip converts a lock, legacy expense rows with an AccountId, argument validation, transfer locks unchanged, dynamic card payoff pays the locked charge and skips one moved past the payment, plan inheritance, rows/summaries/balance/overdraft/cash-flow parity), `OccurrenceLockMatchingTests` (locked amount makes an Exact match, undo restores the scheduled occurrence, locked payment day pulls an out-of-window occurrence into matching, moved-away occurrence not matched, manual link delta), `ApiOccurrenceLockTests` (lock/unlock with amount and `dateOverride`, optional and validated `accountId`, `originalDate`/`occurrenceDate` on rows, summaries/balance/forecast agree, skip by `occurrenceDate`, ProblemDetails validation, docs)
- ✅ Pantry depletion: decay-from-last-count, run-out dates, standing consumption rates, recount/restock, staleness
- ✅ Recipes: cost per serving, optional-ingredient exclusion, duplicate ingredient lines, scaling by headcount
- ✅ Agent API: `BudgetApp.Tests/Api` — missing, invalid, and revoked keys; cookie scheme stays the default; workspace isolation; expense CRUD and plan overlay; checking, credit-card, and loan balance updates; admin, owner, and member key management; a key confined to its workspace; API-key callers cannot create or revoke keys; projection skip/unskip/lock/unlock 404 when the item is missing; `LastUsedAt` written at most once a minute; `GET /api/v1/forecast/overdrafts` (401 without a key, workspace isolation, checking `Overdraft`, card `OverLimit`, no-limit card `tracked: false`, inactive accounts excluded, `atRiskOnly`, `X-Budget-Plan`, `daysAhead` default 180 and 1–3650, amounts equal to `GetAllAccountProjectionSummariesAsync`); bank ingest idempotency and workspace account checks; match/confirm/reject/undo; estimate alias vs fixed/unset amount rules; one-to-one dates; the 25% cap and Fixed auto-update; dry run; `X-Budget-Plan` 400; PATCH partial updates; `GET /api/v1/onboarding` (anonymous JSON and markdown, PathBase, no tenant leak, valid-key `connection` is workspace id and name only, route-catalog completeness both ways, only `/docs` and `/onboarding` are `AllowAnonymous` among `/api/v1` routes other than OpenAPI, API Keys page labels, Start here first, why-use claims, feedback section, always-submit bug reporting, financial connector sign-in, untracked credit card prompts, and credit card setup coaching); `POST/GET /api/v1/feedback` (key required, each type and source, validation, secret rejection, workspace isolation, status filter, 409 duplicate, 429 caps, no PUT/PATCH/DELETE, response omits submitter, key id, and admin note); `/admin/feedback` is `[Authorize(Policy = SystemAdmin)]` and the cross-workspace query lives only in `FeedbackRepository`
- ✅ Match rules: `TransactionMatchRulesTests` (name score, classify, cadence, alias append)
- ✅ Transfer UI grouping: `TransferRulesTests` and `TransferPaymentDisplayTests` (card vs bank destination, payment-mode labels for `StatementBalance` / `CurrentBalance` / fixed paydown, auto-payment list for one card, default new card payment)
- ✅ Spend review: `SpendReviewRulesTests`, `ReviewWindowRulesTests`, and `ApiSpendReviewTests` (missing recurring, unbudgeted category floor, drift, yearly occurrence comparison, exclusive alias assignment, Estimate category coverage, cross-account rent coverage, burst rejection, ended expenses, income/refund/transfer/card-payment exclusions, dismissal and expired-snooze resurfacing, workspace isolation, onboarding coverage, `days` 30/365/730, `startDate`/`endDate`, partial-history `effectiveDays` scaling, and 400 window validation)
- ✅ Account interest: `InterestAccrualCalculatorTests` (penny-exact APY/APR math, posting-day clamping, promo, validation), `InterestProjectionTests` (interest rows in the projection walk, dynamic card payments include interest, statement-day interest, summaries, plan overlay), `ApiAccountInterestTests` (field round trip, PUT keep / PATCH clear, validation, projection rows, plan overlay, docs version), plan apply/clone in `BudgetPlanServiceTests`
- ✅ Account list order: `AccountListOrderingTests` (type rank Checking → Savings → HSA → Brokerage → Credit Card → Loan → Other, balance/owed descending, name and next-activity sorts, inactive last, group subtotals)
- ✅ Income and transfer review: `IncomeTransferReviewRulesTests` and `ApiIncomeTransferReviewTests` (missing paychecks, income drift and stale income, paired transfer-leg dedup, retail card purchase/refund pairs stay unpaired, unstable two-amount Venmo deposits, micro-interest skipped, budgeted credit/reimbursement income not stale, transfer drift and stale transfers, dismissals by findingKey/findingType, existing expense fields unchanged)
- ✅ Category audit: `ApiBankTransactionCategoryTests` (merchant dedup, default exclusions and `includeExcluded`, Estimate/Fixed coverage vs unbudgeted, unrelated one-off expenses stay off `coveredBy`, unaliased Fixed amount-only matches stay off `coveredBy`, Model Y Lease covers Loan payments car payment, `category`/`merchant`/`offset` list filters, workspace isolation, 401, onboarding coverage, `days` 30/365/730, `startDate`/`endDate`, partial-history `effectiveDays` scaling, and 400 window validation)
- ✅ Dynamic card-payment amounts: `DynamicTransferAmountResolverTests` (statement vs current balance, two payments to one card each keep their own walk amount, unresolvable fallback to the mode label) and analysis mapping in `BudgetAnalysisServiceTests` / `ApiAnalysisTests` (resolved next amount, Exempt stays out of allocated totals, stored transfer `amount` unchanged, `resolvedNextAmount` / `resolvedNextDate` on the API).
- ✅ Budget analysis loans and ended items: `BudgetAnalysisServiceTests` and `ApiAnalysisTests`. `BudgetAnalysisService` also reads `IAccountService` (overlay-aware active `LoanAccount` rows) and `ICategoryService`. An active loan (`LoanBalance > 0`, `MonthlyPayment > 0`, `MaturityDate` not before UTC today, `PaymentAccountId` not required) is one `Loan` item (`Id` = loan id, `Monthly`, "Loan payment"). Its category is the first active category named `Loan Repayment`, `Loan`, `Loans`, or `Debt` (`LoanAmortizationCalculator.LoanCategoryNames`, shared with `ResolveCategoryId`), else a synthetic Fixed `Loan Repayment` with id 0. Transfers into an included loan are skipped so the payment counts once. Expenses, incomes, and transfers go through `SpendReviewRules.IsCurrent(item, utcToday)`, so an `EndDate` before today drops out; future `StartDate` and one-time items are unchanged. Tests: active, inactive, zero balance, zero payment, maturity boundaries, no payment account, category preference and inactive-category skip, synthetic fallback, transfer-to-loan dedup (and not when the loan is excluded), plan override, plan deactivation, plan-only loan, `EndDate` yesterday/today/future/null on all three item types, API round trip.
- ✅ Docs version: `ApiOnboardingVersionTests` (version headers on `/me`, `/accounts`, `/expenses`, `/bank-transactions`, `/spend-review`, `/docs`, and `/onboarding`; PathBase on the docs URL; stale `X-Serelium-Known-Docs-Version` adds update headers; current version does not; JSON and Markdown include `docsVersion` and `changelog`; `/me` includes `docsVersion` and `appVersion`; `/docs` matches `/onboarding`)
- 🔄 **Need to add**: UI component tests

#### Before Committing

**MANDATORY CHECKLIST**:
1. ✅ Run all tests: `dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj`
2. ✅ All tests pass (0 failed)
3. ✅ Generate coverage report: Verify >99% coverage
4. ✅ Review coverage gaps: Add tests for any uncovered code
5. ✅ Test realistic user scenarios: Ensure new code has integration tests
6. ✅ Update CLAUDE.md: Document any new testing patterns or requirements

**If Tests Fail**:
- DO NOT commit
- Fix the failing tests or the code causing failures
- Re-run tests until all pass
- Verify coverage hasn't decreased

### Moving Data Between Stacks

Two supported paths, both PostgreSQL-to-PostgreSQL:

- **`make copy-prod-to-staging`** — the normal way to get realistic data into staging. Runs
  `scripts/copy-prod-to-staging.ps1`, which `pg_dump`s prod, drops and recreates staging's
  `public` schema, and restores over `docker cp` (byte-safe, no host port). Requires typing
  `staging` to confirm; prod is only ever read.
- **Import/Export JSON** (Dashboard → Export Data / Import Data) — a portable subset of planning
  data for moving by hand. Covers Categories, Accounts, Expenses, Incomes, and Transfers. Import is
  destructive: it clears existing data first and remaps all foreign keys to the new
  database-assigned IDs. This is **not** disaster recovery (see **Production backups** below).

Pantry, recipe, household, plan overlay, bank transaction, and exception data are **not** currently part of
the Import/Export payload.

### Production backups

Daily disaster-recovery dumps of **production Postgres only**. Staging is disposable
(`make copy-prod-to-staging`). The Dashboard JSON export is a partial snapshot and is not used here.

- **Sidecar**: `docker-compose.backup.yml`, compose project `budget-backup`, container
  `budget-prod-backup`. Image is `postgres:14-alpine` (client only). Joins the existing
  `budget-prod_internal` network; talks to `budget-prod-db` by name.
- **Schedule**: 03:00 in `BACKUP_TZ` (default `America/New_York`) via BusyBox crond.
- **Format**: `pg_dump -Fc` → `BACKUP_DIR/budget-prod-YYYYMMDD-HHMMSS.dump`. Custom format,
  compressed, `pg_restore`-friendly.
- **Where files live**: host bind-mount `BACKUP_DIR` (set in `.env.prod`, default
  `C:/Users/Matthew/Backups/budget`). **Not** the `budget-prod_pgdata` volume, so `make clean`
  cannot eat backups.
- **Retention**: dump files with mtime older than `BACKUP_KEEP_DAYS` (default 14) are deleted
  after each successful dump.
- **One-shot**: `make backup-now` (`scripts/backup-now.ps1`) runs the same `backup.sh` in a
  throwaway container.
- **Restore**: `make backup-restore FILE=budget-prod-YYYYMMDD-HHMMSS.dump` restores into
  **staging** (must type `staging`). `TARGET=prod` restores into production (must type `prod`).
  The target web container is stopped for the restore and started afterwards.
- **Lifecycle**: `make prod-up` / `make up-all` / `make prod-restart` start the sidecar;
  `make prod-down` / `make down-all` stop it first.

Do not add a backup sidecar to staging. Do not dump into the Postgres named volume. Do not hang
daily backups off `ImportExportService`.

### Git Version Control
```bash
# Check status
git status

# Stage changes
git add .

# Commit with message
git commit -m "Description of changes"

# View history
git log --oneline
```

## Development Workflow

**IMPORTANT**: When implementing changes to this codebase, follow this workflow:

1. **Implement Feature**: Write the code for the new feature or bug fix

2. **Write Tests**: Create comprehensive tests that:
   - Model real user behavior and workflows
   - Cover all code paths (>99% coverage required)
   - Test edge cases and error scenarios
   - Follow naming convention: `UserAction_Condition_ExpectedOutcome`

3. **Run Tests**: Execute all tests and verify:
   ```bash
   dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj
   ```
   - All tests must pass (0 failed)
   - Coverage must be >99%

4. **Update CLAUDE.md**: After implementing and testing, update this file with:
   - New entities or services in the appropriate sections
   - New UI pages/routes in the UI Pages and Routes section
   - New patterns or important implementation details
   - Any breaking changes or migration notes
   - New testing patterns or test coverage areas

5. **Commit Changes**: After implementation, testing, AND updating CLAUDE.md:
   - Stage changes: `git add .`
   - Create descriptive commit following guidelines below
   - Commit message must mention testing if tests were added

## Version Control Workflow

**IMPORTANT**: This project uses git for version control. After completing any significant change or feature, you MUST:

1. **Stage your changes**: `git add .` (or specific files)
2. **Create a descriptive commit**: Use clear commit messages that explain what changed and why
3. **Commit format**: All commits should end with:
   ```
   🤖 Generated with [Claude Code](https://claude.com/claude-code)

   Co-Authored-By: Claude <noreply@anthropic.com>
   ```

### When to Commit

**CRITICAL**: ALWAYS run all tests before committing. All tests must pass and coverage must be >99%.

Commit after:
- Adding a new feature or component (with tests)
- Fixing a bug (with regression test)
- Refactoring code (tests still pass)
- Adding or modifying entities (with integration tests)
- Creating or updating migrations (with migration tests)
- Making significant configuration changes (with configuration tests)
- Updating documentation (including this CLAUDE.md file)

**Pre-Commit Checklist**:
1. ✅ All tests pass: `dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj`
2. ✅ Code coverage >99%
3. ✅ New code has corresponding tests
4. ✅ Tests follow user-centric patterns
5. ✅ CLAUDE.md updated with changes

### Commit Message Guidelines

- Use present tense: "Add feature" not "Added feature"
- Be descriptive: "Add CreditCard payment tracking" not "Update files"
- Include context: List key changes in bullet points for larger commits
- Reference what changed: "Update TransactionService to handle transfers"

### Example Commit
```bash
git add .
git commit -m "$(cat <<'EOF'
Add balance projection feature to Accounts page

- Implement ProjectionService.GetAccountProjectionAsync()
- Add 30-day balance projection display
- Include overdraft warnings for negative balances
- Update CLAUDE.md with projection documentation

🤖 Generated with [Claude Code](https://claude.com/claude-code)

Co-Authored-By: Claude <noreply@anthropic.com>
EOF
)"
```

## Adding New Features

### Adding a New Entity

1. Create entity class in `BudgetApp.Core/Entities`
2. Add DbSet to `BudgetDbContext`
3. Configure entity in `BudgetDbContext.OnModelCreating`
4. Create repository interface in `BudgetApp.Core/Interfaces`
5. Implement repository in `BudgetApp.Infrastructure/Repositories`
6. Add repository property to `IUnitOfWork` and a line in `UnitOfWork.InitializeRepositories()`
   (repositories are constructed there by hand — they do **not** need `Program.cs` registration)
7. Create service interface in `BudgetApp.Application/Interfaces`
8. Implement service in `BudgetApp.Application/Services`
9. Register the **service** in `Program.cs` DI (`AddTransient`)
10. `make migrate-add NAME=AddYourEntity`, inspect the generated `Up()`, then `make staging-restart`
    to apply it and verify on real PostgreSQL

**Decide plan-scoping deliberately.** Add `BudgetPlanId` + a global query filter + an `*Override`
table only if the entity should participate in what-if budget plans. Real-world-state entities
(pantry, meals, transactions) stay unfiltered and globally visible — see the comment at the bottom
of `OnModelCreating`. Also avoid declaring an FK from an unfiltered entity into a filtered one; EF
warns about it and the results are surprising.

### Adding a New Service Method

1. Add method signature to service interface in `BudgetApp.Application/Interfaces`
2. Implement in corresponding service class using Unit of Work pattern
3. Use `await _unitOfWork.SaveChangesAsync()` for persistence
4. Wrap multi-step operations in `BeginTransactionAsync()`/`CommitTransactionAsync()` blocks

## Important Notes

### TPT (Table Per Type) Inheritance
- Account is abstract - never instantiate directly
- Use `OfType<T>()` to filter by account type: `context.Accounts.OfType<CreditCardAccount>()`
- Type is implicit in the class - no AccountType enum property
- UI uses a local enum for selecting which concrete type to create
- Pattern matching to determine type: `account is CreditCardAccount`
- To add new account types: create new class inheriting Account, add DbSet to context, create migration

### Balance Projections (On-Demand Calculation)

**IMPORTANT**: Projections are calculated **on-the-fly** from recurring items. NO projected transactions are written to the database.

**How It Works**:
1. **ProjectionService** calculates all projections in-memory by reading recurring items (Expenses, Incomes, Transfers, Loans)
2. **No Database Writes**: Projections are purely calculations - nothing is persisted
3. **Always Current**: Changing a recurring item immediately affects future projections (no stale data)
4. **Performance**: Calculations are fast enough to run on-demand for typical date ranges (30/90/365 days)

**Key Methods**:
- **ProjectionService.GetCashFlowProjectionAsync()**: Calculates overall cash flow across all accounts
- **ProjectionService.GetAccountProjectionAsync()**: Calculates future balance projection for a specific account
- **ProjectionService.GetProjectedBalanceAsync()**: Returns projected balance at a specific future date
- **ProjectionService.GetUpcomingBillsAsync()**: Lists upcoming expenses within a timeframe. Loan payments are not included.
- **ProjectionService.WillAccountOverdraftAsync()**: Checks if an account goes negative at any point in the window (the summary's `WillOverdraft`)
- **ProjectionService.GetNextOverdraftDateAsync()**: Finds the first date an account will overdraft (the summary's `FirstOverdraftDate`)
- **ProjectionService.GetAllAccountProjectionSummariesAsync(daysAhead)**: Batch per-account summary used by the Accounts page. Returns `AccountProjectionSummary` per account containing `ProjectedBalance`, `WillOverdraft`, and overdraft-warning details: `FirstOverdraftDate`/`FirstOverdraftAmount` (first date the running balance/available credit drops below 0 and the amount there) and `WorstOverdraftDate`/`WorstOverdraftAmount` (deepest dip in the window). Read off the same per-account rows as `GetAccountProjectionAsync` (one ledger, starting today at the stored balance), so summaries and rows agree to the cent; for credit cards the "balance" is available credit (limit − debt), so below 0 means over limit. A credit card with no limit is exempt (it can never be over limit) — all overdraft fields stay null.

**Projection Generation Logic** (in `GenerateProjectedTransactionsInMemory()`):
1. Load all active recurring items (Expenses, Incomes, Transfers, Loans, Credit Cards)
2. For each recurring item, calculate occurrence dates based on frequency (Daily, Weekly, Monthly, etc.)
3. Generate in-memory Transaction objects for each occurrence
4. For Transfers with dynamic amounts, calculate the amount based on projected credit card balances
5. For Loans, generate the shared amortization schedule for that loan's interest method, contractual first payment, and maturity date. Post +principal on the loan and, when a paying account is set, debit the scheduled payment there (the final payment is remaining principal plus that period's interest). Category is a workspace category named Loan, Loans, or Debt, else Uncategorized, else 0. `LoanAccountId` is in-memory only.
6. Sort all transactions chronologically
7. Calculate running balances by applying transactions in order

**Dynamic Transfer Amounts**:
- Transfers can have dynamic amounts based on credit card balances (e.g., pay full statement balance)
- Dynamic amounts are calculated using **projected** balances, not database balances
- This prevents exponential growth when multiple dynamic transfers target the same card
- Example: Two transfers both pay "statement balance" - second transfer sees first transfer's payment in its calculation

**UI Integration**:
- Accounts page shows balance projections (30/90/365 day timeframes) with overdraft warnings
- Projection timeframe selector updates all account projections dynamically
- AccountDetail page shows projected balances but only displays actual (completed) transactions
- No "Refresh Projections" button needed - projections are always current

**What Changed** (Architectural Refactors):

**First Refactor** (Projection Generation → On-Demand Calculation):
- **Removed**: `GenerateProjectedTransactionsAsync()` and all projection-generation code from TransactionService
- **Removed**: `ClearProjectedTransactionsAsync()` - no longer needed since nothing is persisted
- **Removed**: `GetProjectedTransactionsForAccountAsync()` - use ProjectionService instead
- **Removed**: "Refresh Projections" button from Accounts page UI
- **Improved**: Projections are always accurate and never become stale
- **Improved**: No database pollution with fake future transactions
- **Improved**: Changing recurring items instantly affects projections

**Second Refactor** (Transaction-Free Architecture):
- **Removed**: Entire TransactionService and ITransactionService
- **Removed**: Transaction creation from CreditCardService.MakePaymentAsync()
- **Removed**: Transaction creation from ExpenseService.PayExpenseAsync()
- **Removed**: Transaction deletion UI from AccountDetail page
- **Result**: Pure projection-only app - balances updated directly, no transaction tracking
- **Philosophy**: Use Monarch for spending tracking, use BudgetApp for projection planning
- **Later addition**: `BankTransaction` matching does not bring `TransactionService` back. It stores an outside feed and skips projected occurrences. It does not write `Transaction` rows.

### UI Pages and Routes
- **/** - Dashboard page with summary statistics, Import/Export functionality. Accounts overview groups by type (Checking, Savings, HSA, Brokerage, Credit Cards, Loans, Other) via `AccountListOrdering`, with a type filter, Balance/Name/Next activity sort, and group count plus subtotal. The same helper orders Accounts groups and every account dropdown.
- **/accounts** - Accounts page with:
  - Grouping by type (Checking, Savings, HSA, Brokerage, Credit Cards, Loans, Other) and the shared `AccountListOrdering` sort
  - Overdraw/over-limit warning column (per timeframe: 6 months / 1 year / 3 years): shows the first date the account goes negative, days until, the amount, and the worst (deepest) dip if it occurs later. Replaces the former end-of-period projected-balance column.
  - Quick edit balance
- **/expenses** - Expenses page with sorting, grouping, bulk import, payment account assignment
- **/incomes** - Income page with sorting, grouping, deposit account assignment
- **/transfers** - Transfers page with sorting, grouping, from/to account assignment
- **/creditcards** - Credit cards page with payment tracking and projections
- ~~**/projection**~~ - removed; use `/all-projections`
- **/plans** - Budget Plans page for what-if scenario planning (create, rename, apply, delete plans)
- **/api-keys** - Create and revoke workspace-scoped API keys. A system admin picks any workspace. A workspace owner manages that workspace only. Members see an explanation and cannot create or revoke. The plaintext is shown once. API-key callers cannot create or revoke keys.
- **/admin/feedback** - System admin only. Lists feedback from every workspace and sets status plus an admin note. The API cannot change status. The nav link is shown only to system admins.
- **/analysis** - Budget Analysis page showing monthly breakdown by category type
- **/pantry**, **/recipes**, **/household** — **unregistered** (404). Page files and services remain.
- **Note**: Income page uses route `/incomes` (plural) to avoid naming conflict with Income entity class
- **Note**: The Blazor template leftovers `/counter` and `/weather` were deleted; don't reintroduce them.

### Import/Export Feature
- **Export**: Exports a portable subset of planning data (Categories, Accounts, Expenses, Incomes, Transfers) to JSON. This is not disaster recovery — use `make backup-now` / the daily sidecar for full Postgres dumps.
  - Transactions are NOT exported (they're generated from recurring items)
  - Uses polymorphic JSON serialization for Account TPT inheritance
  - Filename format: `budget-backup-{date}-{time}.json`
  - Triggered from "Export Data" button on Dashboard
- **Import**: Replaces all existing data with imported JSON
  - Shows preview of data to be imported (entity counts)
  - Requires confirmation checkbox before import
  - Clears all existing data first (destructive operation)
  - **Foreign Key Remapping**: Database assigns new IDs during import, so all foreign keys are remapped:
    - Categories imported first, old→new ID mapping created
    - Accounts imported second, old→new ID mapping created
    - Expenses, Incomes, Transfers: `CategoryId` remapped to new category IDs
    - Expenses: `PaymentAccountId` remapped to new account IDs (if exists)
    - Incomes: `DepositAccountId` remapped to new account IDs (if exists)
    - Transfers: `FromAccountId` and `ToAccountId` remapped to new account IDs (if exist)
  - **DateTime Handling**: All DateTime fields converted to UTC for PostgreSQL compatibility
  - Automatically regenerates projected transactions after import
  - Supports drag-and-drop and file upload
  - Located in modal on Dashboard page
- **Service**: `ImportExportService` (BudgetApp.Application/Services/ImportExportService.cs)
  - Handles JSON serialization/deserialization and data management
  - Uses transaction for atomic import (all-or-nothing)
  - `AccountPolymorphicConverter` custom JSON converter for TPT inheritance
- **DTO**: `BudgetDataExport` contains all exportable entities plus metadata (export date, version, summary counts)
- **JavaScript**: `downloadFile()` function in `wwwroot/app.js` triggers browser download
- **Testing**: See `ImportExportIntegrationTests.cs` and `PostgreSQLCompatibilityTests.cs` for test coverage

### DataTable State Persistence
- **Purpose**: Maintains filter, sort, and grouping state when navigating between pages
- **Persistence**: Uses browser SessionStorage (persists during current session only, not across browser restarts)
- **Applied to**: Expenses page, Incomes page, Transfers page
- **Implementation Pattern**:
  - `TableState` model classes in `BudgetApp.Web/Models/TableState.cs`:
    - `TableState`: Contains Filters, Sort, and GroupByColumnName
    - `ColumnFilterState`: Serializable representation of ColumnFilter with conversion methods
    - `ColumnSortState`: Serializable representation of ColumnSort with conversion methods
  - JavaScript Interop functions in `wwwroot/app.js`:
    - `saveTableState(key, stateJson)`: Saves state to SessionStorage
    - `loadTableState(key)`: Loads state from SessionStorage
    - `clearTableState(key)`: Removes state from SessionStorage
  - DataTable component (`DataTable.razor` / `DataTable.razor.cs`):
    - Has `GroupByColumnName` parameter for parent pages to control grouping
    - `ApplyGrouping()` and `ClearGrouping()` fire Group events to parent page
    - `OnParametersSet()` applies grouping when GroupByColumnName parameter is set
  - Each page has unique StateKey (e.g., `tableState_expenses`, `tableState_incomes`, `tableState_transfers`)
  - State is loaded in `OnAfterRenderAsync` on first render only (using `isFirstRender` flag)
  - State is saved in `HandleTableAction` after any filter/sort/group change
  - Loaded state is applied by:
    - Calling `ApplyFiltersAndSort()` for filters and sorting
    - Setting `currentGroupByColumn` which is passed to DataTable's `GroupByColumnName` parameter
- **Benefits**: User can navigate away from a page and return to see the same filtered/sorted/grouped view

### Budget Plans (Diff/Overlay Model)

Budget Plans are **overlays on top of the real budget**, not independent copies. The real budget (`BudgetPlanId IS NULL`) is the single source of truth; plans store only per-field overrides and plan-only additions on top.

When a user updates the real budget (e.g., changing an expense amount), every plan automatically sees the new value — unless the plan has its own override on that specific field. This is the key behavior change from the previous deep-copy model.

#### Entity Categories in Plan Context

Five categories of data exist in plan context:

| Category | Storage | When in plan, visible? |
|---|---|---|
| Real entity | `Expense.BudgetPlanId = null` (etc.) | Yes (unless tombstoned in this plan) |
| Plan-only addition | `Expense.BudgetPlanId = planId` | Yes, only in this plan |
| Field override on real | `ExpenseOverride` row, FK to real Expense | Applied at read time when in this plan |
| Tombstone on real | `ExpenseOverride` row with `IsTombstone = true` | Hides the real entity in this plan |
| Plan exception (skip/lock) | `RecurringItemException.BudgetPlanId = planId` | Plan-scoped (each plan independent) |

**Entities with overlay support** (per-field overrides + tombstone): Account, Expense, Income, Transfer (and the TPT Account subclasses CheckingAccount, SavingsAccount, CreditCardAccount, LoanAccount).

**Entities with plan-scoping only** (no overlay): RecurringItemException (plans own their own skips/locks independently).

**Shared reference data** (always real, never plan-scoped): Category. Categories are global; creating, editing, or deleting one always operates on the real-budget row regardless of plan context. Per-entity category assignment (e.g., `Expense.CategoryId`) can still be overridden in a plan via the normal override mechanism on Expense/Income/Transfer.

#### Override Entities (`BudgetApp.Core/Entities/`)

`ExpenseOverride`, `IncomeOverride`, `TransferOverride`, `AccountOverride` — one row per `(BudgetPlanId, TargetEntityId)`. Schema:
- `BudgetPlanId` FK → BudgetPlan (cascade delete)
- `[Target]Id` FK → real entity (cascade delete)
- `IsTombstone` bool — true means hide the real entity in this plan
- Every overridable real-entity field mirrored as **nullable**
- `OverriddenFields` CSV — names of fields intentionally overridden. A field counts as overridden iff it appears in the CSV, regardless of whether the column value is null. This disambiguates "set to null" from "inherit real value."

`AccountOverride` is denormalized: one table holds every overridable field from all Account subclasses (CheckingAccount/SavingsAccount/CreditCardAccount/LoanAccount), all nullable. Service-layer logic ensures subclass-specific overrides only apply to the matching subclass.

#### Global Query Filters

- Overlay entities (`Account`, `Expense`, `Income`, `Transfer`, `Category`): `BudgetPlanId == null || BudgetPlanId == CurrentPlanId` — real + active plan visible.
- `RecurringItemException`: `BudgetPlanId == CurrentPlanId` — strict plan-scoping at the filter level (keeps the write path safe: skip/lock/unskip/unlock only ever touch plan-scoped rows). Read-time inheritance of real-budget exceptions into plans is layered on top by the projection loader, NOT the filter — see **RecurringItemException Behavior** below.
- Override tables (`*Override`): `BudgetPlanId == CurrentPlanId` — only the active plan's overrides visible.

#### Services

- **`IPlanContextService` / `PlanContextService`**: Scoped service tracking the active plan. `SetActivePlan(id, name)` switches; `OnPlanChanged` event for UI updates.
- **`IPlanOverlayService` / `PlanOverlayService`**: Stateless pure-merge helper. Methods:
  - `MergeExpenses(reals, planOnly, overrides) → IReadOnlyList<Expense>` (similar for Income/Transfer/Account). Returns **cloned** entities, never tracked EF instances.
  - Static helpers: `ParseOverriddenFields(csv)`, `SerializeOverriddenFields(set)`, `DiffField(...)` overloads.
- **`IBudgetPlanService` / `BudgetPlanService`**:
  - `CreatePlanAsync(name, desc)`: Inserts a single BudgetPlan row. No data copy.
  - `ClonePlanAsync(sourceId, name)`: Copies override rows + plan-only entities + plan-scoped RecurringItemExceptions from source to new plan. Real budget untouched.
  - `ApplyPlanAsync(planId)`: For each plan override → if tombstone, hard-delete real entity; else copy override fields into real entity. Promotes plan-only entities to real (sets `BudgetPlanId = null`). Deletes plan (cascades remaining overrides/exceptions). **No archive plan is created.**
  - `DeletePlanAsync(planId)`: Cascade deletes the plan; FK cascades take care of overrides, plan-only entities, and exceptions.
  - `RenamePlanAsync(planId, newName)`: Unchanged; validates uniqueness.

#### Service-Layer Read/Write Routing

`ExpenseService`, `IncomeService`, `TransferService`, `AccountService` each:
- **Read methods** (`GetAllXxxAsync`, `GetXxxByIdAsync`): Load real + plan-only entities via the (loosened) query filter, fetch overrides, call `IPlanOverlayService.MergeXxx`. Returns merged DTOs.
- **Update methods** (`UpdateXxxAsync`): If no plan active OR target is plan-only, mutate the entity directly. If plan active AND target is real, upsert an `XxxOverride` row containing only the fields that differ from real (tracked via `OverriddenFields` CSV).
- **Delete methods** (`DeleteXxxAsync`): No plan / plan-only → hard-delete. Plan + real target → upsert a tombstone override.
- **Create methods** (`CreateXxxAsync`): Tag new entity with `BudgetPlanId = _planContext.ActivePlanId` (real if no plan, plan-only otherwise).

`ProjectionService` uses overlay-aware private loaders (`LoadMergedExpensesAsync`, `LoadMergedAccountByIdAsync`, etc.) so projections in plan context reflect overrides automatically.

#### Migration

The `20260516_AddPlanOverlayTablesAndWipeExistingPlans` migration creates the four override tables AND wipes all pre-existing plan data (`DELETE FROM ... WHERE BudgetPlanId IS NOT NULL` on each entity, plus `DELETE FROM BudgetPlans`). Real budget is preserved. This is destructive and intentional — old deep-copy plan rows are incompatible with the new model.

#### RecurringItemException Behavior

Real-budget skips and locks are **inherited into every plan** at projection time, mirroring how field overrides inherit real entities. Real-budget exceptions are authoritative: a plan can never override or remove them, and they never see plan-created exceptions in return.

- **Read path (inheritance):** `ProjectionService.LoadMergedExceptionsAsync()` is the single load point for all three projection consumers (`GetAllAccountsProjectionAsync`, `GetAccountProjectionAsync`, `GenerateProjectedTransactionsInMemory`). In real-budget context it returns `GetActiveExceptionsAsync()` (filter already yields only `BudgetPlanId == null`). In plan context it reads real + plan exceptions via `FindUnfilteredAsync` (bypassing the strict filter) and unions them through `IPlanOverlayService.MergeExceptions(reals, planOnly)`. The merge emits every real row, then each plan row whose occurrence key — `(ItemType, ItemId, SkipDate.Date, AccountId)` — isn't already excepted on the real budget (real wins on collision).
- **Write path (plan-scoped):** `SkipProjectedItemAsync` / `LockProjectedAmountAsync` / `UnskipProjectedItemAsync` / `UnlockProjectedAmountAsync` are unchanged. They resolve existing rows via `GetExceptionAsync`, which goes through the strict global filter, so when a plan is active they can only ever create/modify rows with `BudgetPlanId = ActivePlanId` — never the real (`null`) rows. A plan may still add its own skip/lock on an occurrence the real budget hasn't excepted. (Consequence: the un-skip button in a plan is a no-op on an *inherited* real skip — real exceptions are authoritative by design.)
- **Cloning:** `ClonePlanAsync` still copies only plan-scoped (`BudgetPlanId == sourcePlanId`) exception rows; real rows are inherited at read time, never copied.

No schema change was required — this is a pure read-time union (no tombstone/removal marker on `RecurringItemException`).

**DbContext Factory Pattern**: `Program.cs` uses `AddDbContextFactory<BudgetDbContext>` instead of `AddDbContext` to prevent concurrent operation errors in Blazor Server. Each `UnitOfWork` creates its own DbContext from the factory.

### Bank data (no built-in bank link)
- The app has no Plaid or other bank-aggregator client. Agents prompt the user to sign in to the agent's financial connector (for example, Plaid in Grok Bot) and then bring that bank data: balances via `PUT /api/v1/accounts/{id}/balance` and transactions via `POST /api/v1/bank-transactions/ingest`, which feeds the transaction matcher. Do not ask the user to link a bank inside this app.
- Legacy `PlaidItem`/`PlaidAccount`/`AccountPlaidMapping` tables (in `BudgetApp.Core/Entities/Plaid/`) are still mapped in `BudgetDbContext` only so the EF model and the prod tables stay unchanged (no dropping migration). Nothing reads or writes them. Do not add code that uses them, and do not drop them without an explicit, backed-up migration approved by Matthew.

### General
- All entities have `IsActive` flag for soft deletes
- Use nullable foreign keys and `SetNull` on delete to maintain referential integrity
- Decimal properties use `decimal(18,2)` column type
- Date/time uses UTC (`DateTime.UtcNow`)
- CreditCardAccount has calculated properties (AvailableCredit, DaysUntilPayment, DaysUntilStatement) that are not persisted
- Expenses link to payment account via `PaymentAccountId` (not string-based PaymentMethod)
- Incomes link to deposit account via `DepositAccountId`
- Transfers link to both FromAccount and ToAccount
- Transfer transactions are created in pairs but can be deleted independently (important for handling pending credit card transactions)
- Always update this CLAUDE.md file with new information after implementing changes 