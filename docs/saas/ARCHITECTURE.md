# Hosted Budget SaaS — architecture

Slice 0 design. No application code is in this change. Phase 1 builds and tests this locally at zero cloud cost. Matthew's personal stacks (`budget-prod` on port 8090, `budget-staging` on 8091) stay as they are. The hosted product is a separate instance. Personal data is never migrated to AWS.

Prices below are us-east-1 on-demand list prices, checked against public price-list compilations dated November–December 2026. Re-check the AWS price list before the first `terraform apply`. Nothing in this document is a bill.

## What the app does today

These facts are the ground the design sits on. SaaS mode extends them. It does not replace them while `Saas:Enabled` is false.

**Layers.** Core holds entities and ports. Application holds use cases and does not reference EF, Identity, or vendor SDKs. Infrastructure implements the ports (EF Core, ASP.NET Identity, Plaid). Web is the composition root (Blazor Server, Razor Pages, `Program.cs`). `LayeringTests` fails the build if a project references outward.

**Auth.** Cookie session named `budget.auth` (HttpOnly, SameSite Lax, `SecurePolicy.SameAsRequest`, 14-day sliding expiration). Login is the anonymous Razor Page `/login`. `PasswordSignInAsync` takes a **username**, with lockout after 5 failures (Identity's default lockout window is 5 minutes). There is no public signup, no email verification, and no self-service password reset. A system admin resets a password from `/admin/users` by generating an Identity token and consuming it in the same request (`UserAdministrationService.ResetPasswordAsync`). Password rules: length 8, one uppercase, one digit, non-alphanumeric not required.

**Who exists.** `IdentityBootstrap.EnsureAdminAsync` runs after migrations, and only when `AspNetUsers` is empty. It creates username `TheMallard`, `IsSystemAdmin = true`, and makes that user the owner of the first workspace (named `Personal` if it has to create one). The password comes from `ADMIN_BOOTSTRAP_PASSWORD`. Later users are created by the system admin (`/admin/users`, including "new user + new workspace") or by a workspace owner (`/workspace-users`, members of their own workspace only). `ApplicationUser` already has Identity's `Email`, `NormalizedEmail`, and `EmailConfirmed` columns. Nothing in the running app sets them. `RequireUniqueEmail` is false.

**Workspaces.** One workspace is one budget (the real budget plus what-if plans). A user has exactly one `WorkspaceId`. Many users can share a workspace. `OwnerUserId` on `Workspace` is the owner. Claims `workspace_id`, `is_system_admin`, and `is_workspace_owner` are added by `AppClaimsPrincipalFactory`. `IWorkspaceContext` is set for Blazor in `WorkspaceGate`, and for the API by `ApiWorkspaceMiddleware` **before** endpoint services are constructed, because `UnitOfWork` copies the workspace into its `DbContext` in its constructor.

**Tenant isolation.** `IWorkspaceScoped` entities get an EF query filter: `CurrentWorkspaceId != null && entity.WorkspaceId == CurrentWorkspaceId`. No workspace on the context means no tenant rows. Inserts stamp `WorkspaceId` when it is 0. `Workspace`, `ApplicationUser`, and `ApiKey` are not `IWorkspaceScoped`. Cross-workspace ids look missing and return 404. This is already covered by `WorkspaceQueryFilterTests`, `WorkspaceIsolationTests`, and `ApiWorkspaceIsolationTests`.

**API keys.** Created and revoked only on the signed-in page `/api-keys`, by the system admin (any workspace) or that workspace's owner. A member cannot. `POST /api/v1/api-keys` and `DELETE /api/v1/api-keys/{id}` always return 403. The plaintext is `bgt_` plus 32 random bytes, shown once in component state, and stored only as uppercase hex SHA-256 (`KeyHash`) plus a display prefix. A key is bound to one `WorkspaceId`. On use it acts as **the current owner of that workspace**: `IsWorkspaceOwner` true, `IsSystemAdmin` always false. Cookie auth is not accepted on `/api`. Anonymous routes are `GET /api/v1/openapi.json` and `GET /api/v1/onboarding` only. Onboarding must not leak workspace data. A valid key may add `connection` with `keyValid`, `workspaceId`, and `workspaceName` only. The catalog test fails if a `/api/v1` route (other than `openapi.json`) is missing from `OnboardingCatalog`, or if the catalog names a route that is not registered.

**Migrations.** PostgreSQL is the only server. The app calls `Database.Migrate()` on startup. That is how `make staging-restart` and `make prod-restart` apply schema. There is no `EnsureCreated` fallback. A database that has tables but no `__EFMigrationsHistory` throws with the baseline SQL. Design-time scaffolding uses `BudgetDbContextFactory` (dummy localhost Npgsql connection, never opened). New migrations must be scaffolded with the Npgsql provider. Personal startup behaviour stays exactly this while SaaS mode is off.

**Data protection.** Cookie and antiforgery keys use `SetApplicationName("BudgetApp")`. Personal compose sets `DataProtection:KeysPath` to a named volume (`budget-prod_dataprotection` / `budget-staging_dataprotection`). The image currently runs as root so it can write that mount. The xUnit host leaves the path empty and uses an ephemeral ring.

**Other surfaces that SaaS must not break.** Feedback status changes only on `/admin/feedback` (system admin). The API can file and read feedback for its own workspace and cannot change status. Import/export is the Dashboard JSON export (`IImportExportService`), not an API route. Plaid, pantry, and user administration are not in the agent API.

## Components and request flow

```
Browser (Blazor Server circuit, WebSocket)
  or agent (HTTPS JSON, X-Api-Key or Authorization: Bearer)
        |
        v
Route 53 alias
        |
        v
ALB :443 (ACM)  --sticky cookie-->  ECS Fargate task(s), private subnet, :8080
        |                                  |
        |                                  +--> RDS PostgreSQL (private)
        |                                  +--> SES (transactional mail)
        |                                  +--> Stripe API (outbound, when billing)
        |
Stripe webhooks hit the ALB, not the agent API

Operator / agent on a laptop
        |
        v
budgetops  --AWS APIs-->  ECR, ECS, RDS snapshots, Secrets Manager, Cost Explorer, CloudWatch Logs
```

A request walks the same pipeline the app uses now, with SaaS steps added only when the flag is on:

1. Forwarded headers (one hop). The ALB sets `X-Forwarded-Proto=https`. There is no `/budget` path prefix on the hosted site, so `X-Forwarded-Prefix` stays unused there. Personal Caddy behaviour is unchanged.
2. HTTPS redirect and HSTS, only when SaaS mode is on (see the flag section).
3. Authentication. Cookie scheme for the UI. `ApiKey` scheme for `/api`.
4. `ApiWorkspaceMiddleware` for `/api`, still skipping OpenAPI and onboarding. The Stripe webhook path is not under `/api/v1` and does not use an API key.
5. Entitlement check, only when SaaS mode is on and the workspace is gated. Reads proceed. Writes return 402 except the cases in the billing section.
6. Existing endpoint filters and EF query filters.

Blazor Server needs a long-lived WebSocket. The ALB idle timeout is 4000 seconds (the ALB maximum). The target group enables load-balancer cookie stickiness for 24 hours. A circuit lives on the task the cookie pins. Losing that task drops the circuit. The user refreshes and gets a new circuit. Session cookies survive because the data-protection keys are in the database, not on the task disk.

**Migration task.** The web service does not migrate when SaaS mode is on and `Saas:MigrateOnStartup` is false. `budgetops deploy` runs a one-off ECS task from the same image with `MigrateOnly=true`. That process runs the existing baseline guard and `Database.Migrate()`, then exits without starting Kestrel. The service rolls only after the task exits 0. Personal stacks never set that flag, so they keep migrating on startup.

**Health.** `GET /healthz` is anonymous, is not under `/api/v1`, and is not an onboarding route. It runs `SELECT 1` and returns `200` with `{"status":"ok"}`. It returns 503 when the database is unreachable. It returns no tenant data, no version string that includes a secret, and no connection string. The ALB target group and the container `HEALTHCHECK` both use it. HTTPS redirection skips `/healthz`, because the ALB probes the task over HTTP and does not send `X-Forwarded-Proto`. A redirect there would mark healthy tasks unhealthy.

## SaaS flag and what it gates

Configuration section `Saas`. The default in committed `appsettings.json` is `Enabled: false`. Personal `.env.prod` and `.env.staging` do not set it. Absent means false.

| Concern | `Saas:Enabled=false` (personal, and the xUnit default) | `Saas:Enabled=true` (hosted, and `docker-compose.saas.yml`) |
|---|---|---|
| Startup `Migrate()` | Always, as today | Only if `Saas:MigrateOnStartup` is true. Hosted sets it false. The local SaaS compose stack sets it true because there is one app container. |
| `IdentityBootstrap` | Unchanged. Creates `TheMallard` when there are no users. | Same. The hosted database starts empty, so the bootstrap admin is still Matthew's system admin. |
| `/login` | Username and password. Copy and cookie flags unchanged. | One field accepts email or username, so `TheMallard` and a customer email both work. Generic failure text. |
| `/signup`, `/verify-email`, `/forgot-password`, `/reset-password` | Not mapped. The URL is 404. | Mapped, anonymous. |
| `/terms`, `/privacy` | Not mapped. | Mapped, anonymous, banner marked **DRAFT**. |
| `/admin/tenants` | Not mapped. | System admin only. |
| Email verification and self-service reset | Off. | On. Mail goes through `ITransactionalEmail`. |
| `RequireUniqueEmail` | false, as today. | true. |
| Billing gate, Stripe webhook, Checkout, Customer Portal | Off. No 402s. | On. |
| Auth and API rate limits described below | Off. Feedback's existing 20/hour and 200/day caps stay, because they already ship. | On, in addition to the feedback caps. |
| Cookie `SecurePolicy` | `SameAsRequest` | `Always` |
| HSTS, HTTPS redirect, extra security headers | Off, unless the existing `Security:EnableHttpsRedirect` is set (it stays unset on the personal stacks). | On. |
| Data-protection key storage | File ring when `DataProtection:KeysPath` is set, otherwise ephemeral in tests. | Database table. The file path is ignored so a hosted task does not depend on a volume. |
| Onboarding copy | Today's text. | Adds signup, billing, and API-key setup. Still anonymous, still no tenant data. |
| `GET /api/v1/me` | Today's fields only. | Same fields, plus `subscriptionStatus` and `writesAllowed`. |

`Saas:TrialDays` and `Saas:GraceDays` are read only when the flag is on. Placeholders until Matthew sets them: 14 and 7. They are not a pricing decision.

Committed config never contains a real key. Tests and the local compose file use obvious fakes (`sk_test_fake_budget_saas`, `whsec_test_fake_budget_saas`).

## Data model changes

All of these are additive EF migrations, scaffolded with Npgsql. Personal startup will apply them on the next `make staging-restart` / `make prod-restart`. With the flag off, the new columns stay null and the new tables stay empty. No backfill rewrites tenant rows. No migration drops or retypes an existing column.

**Users.** No new user table. Signup fills the Identity columns that already exist:

- `UserName` and `Email` are both the email address. `TheMallard` keeps a username and a null email.
- `EmailConfirmed` is false until the verification link is consumed.
- `WorkspaceId` is the new workspace. `IsSystemAdmin` is false.

Verification and reset tokens are Identity's data-protection tokens (`AddDefaultTokenProviders` is already registered). They are not stored. Default lifetime is one day. A token is single-use because Identity rejects it after the stamp changes. The link's security depends on the key ring, which is why hosted mode stores that ring in the database.

**Workspace billing columns** (all nullable or defaulted so old rows stay valid):

| Column | Purpose |
|---|---|
| `SubscriptionStatus` | `none`, `trialing`, `active`, `past_due`, `canceled`, `unpaid`, `incomplete`. Existing rows stay `none`. |
| `TrialEndsAt` | When the local trial stops granting writes. |
| `GraceUntil` | When a `past_due` workspace loses writes. |
| `CurrentPeriodEnd` | Stripe period end. Used while `canceled` but still inside the paid period. |
| `CancelAtPeriodEnd` | Informational. Stripe keeps status `active` until the period ends. |
| `StripeCustomerId` | `cus_...`, unique when not null. |
| `StripeSubscriptionId` | `sub_...`, unique when not null. |
| `StripePriceId` | The price the subscription is on. |
| `PlanCode` | App label, default `household`. Not a second source of truth once Stripe ids exist. |

**`ProcessedStripeEvents`.** `EventId` (Stripe `evt_...`) is the primary key. Columns: `EventType`, `ReceivedAt`, `WorkspaceId` (nullable), `Outcome` (`processed` or `ignored`). The handler inserts the id before it mutates a workspace. A duplicate insert is a 200 and does no work. A failure deletes the row (or never commits it) so Stripe's retry can run again. The raw payload is not stored.

**`AuditEvents`.** Append-only. Not `IWorkspaceScoped`, so a query filter cannot hide a row from the system admin, and a tenant request cannot read the table through a repository that forgets a filter. No `/api/v1` route exposes it.

| Column | Notes |
|---|---|
| `Id` | bigint identity |
| `OccurredUtc` | |
| `EventType` | `signup`, `email_verified`, `login`, `login_failed`, `password_reset_requested`, `password_reset_completed`, `api_key_created`, `api_key_revoked`, `subscription_changed`, `admin_action` |
| `WorkspaceId` | nullable (failed login before a user is known) |
| `ActorUserId` | nullable, no FK (the user row must be able to disappear later without deleting history) |
| `ActorApiKeyId` | nullable, no FK |
| `Summary` | short text. No password, token, API key, or Stripe secret. |
| `MetadataJson` | optional. Stripe event id, old status, new status. Same redaction rule. |
| `IpAddress` | nullable. Stored for auth events only. |

The system admin reads recent rows on `/admin/tenants`. Owners do not get an audit UI in phase 1.

**`DataProtectionKeys`.** The table from `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore` (`Id`, `FriendlyName`, `Xml`). Used only when SaaS mode persists keys to the database. The personal file ring is a different store on a different machine. Cookies do not need to decrypt across those two instances.

**API keys.** Unchanged shape. Create and revoke gain an audit row in the existing UI path. The API still cannot create or revoke.

## Auth and tenant isolation

**Signup** (flag on) calls a Core port `ISaasAccountService`, implemented in Infrastructure next to `UserAdministrationService`, because it has to use `UserManager`. Application code does not take a dependency on Identity. The steps:

1. Reject a blank email or a password that fails the existing Identity rules.
2. Always respond with the same page: "Check your email." A duplicate email does not get a different message. The address is rate-limited so this is not a free probe.
3. On a new email: create a workspace named from the local-part (the user can rename it later in the existing workspace UI), create the user as its `OwnerUserId`, leave `EmailConfirmed` false, write an audit row, and send one verification message.
4. Do not sign the user in.

**Verification.** The link carries the user id and the Identity token. `ConfirmEmailAsync` sets `EmailConfirmed`. The user then signs in. A bad or expired token gets a generic failure and a resend control.

**Login.** Unconfirmed users get the same generic error as a bad password, plus the resend path when the email matches an unconfirmed user. That resend is the one place a known address changes behaviour, and it is behind the auth rate limit. Lockout stays as it is today (5 failures). Failed and successful logins write audit rows when the flag is on. When the flag is off, login does not write audit rows and does not query the email column.

**Password reset.** Anonymous form. Always the same "Check your email" response. The message contains a one-day link. `ResetPasswordAsync` consumes the token. This does not go through `UserAdministrationService`, which remains the admin tool.

**System admin.** Still `ApplicationUser.IsSystemAdmin` and `AppPolicies.SystemAdmin`. An API key never receives that claim. `/admin/users`, `/admin/feedback`, and `/admin/tenants` all use the policy plus an in-page check, the same pattern feedback uses now. The admin bypasses the billing write gate so Matthew can operate the host. A customer's API key cannot, because it is never a system admin.

**Isolation rules the new code has to keep:**

- A signup cannot choose a workspace id. It always creates one and becomes its owner.
- Stripe events select the workspace by `StripeCustomerId`, not by a client-supplied id.
- Admin tenant queries use an explicit admin method, the way `IFeedbackRepository.ListAcrossWorkspacesAsync` does. They are not a query-filter bypass sprinkled through repositories.
- `GET /api/v1/onboarding` still does not set `IWorkspaceContext`.
- Tests must show workspace A cannot read or write workspace B's accounts, expenses, plans, feedback, or API-key list through the UI services or through `/api/v1`, including when A sends B's ids and when A is gated, trialing, or unpaid.

## Billing and entitlements

One placeholder product, `PlanCode = household`. The Stripe Price id lives in `Saas:Stripe:PriceId`. Amounts are not hard-coded. Matthew sets the price in Stripe and puts the id in the secret/config store.

The trial is **local**. Signup does not call Stripe. That keeps signup working when Stripe is down, and it lets the local stack test signup without a card. Stripe becomes the source of truth once a subscription id is stored.

**Write access** when the flag is on. The system admin always has writes. Everyone else:

| Status | Writes allowed when |
|---|---|
| `none` | Never. New rows only exist before signup finishes; signup sets `trialing`. |
| `trialing` | `now < TrialEndsAt`. No Stripe call. |
| `active` | Always. |
| `past_due` | `GraceUntil` is set and `now < GraceUntil`. The first transition into `past_due` sets `GraceUntil = now + GraceDays` if it was empty. Returning to `active` clears it. |
| `canceled` | `CurrentPeriodEnd` is set and `now < CurrentPeriodEnd`. A trial that ends with no subscription becomes `canceled` with a null period end, so writes stop. |
| `unpaid` | Never. Stripe has exhausted retries. |
| `incomplete` | Only if the local trial is still in the future (the person started Checkout during the trial). Otherwise never. |

**What a gated workspace can still do.** Sign in, read the UI, call `GET` on `/api/v1`, and export the Dashboard JSON (`ExportAllDataAsync`). Revoke an API key in the UI (a security action, still not via the API). Change password, sign out, and open Checkout or the Customer Portal. File feedback (`POST /api/v1/feedback`) under the existing caps, so they can say the bill is wrong. Everything else that creates or mutates tenant data returns **402** ProblemDetails on the API, and the button is disabled in the UI. That includes import, Plaid sync, balance edits, and creating an API key. Reads of another workspace are still 404, not 402.

**Checkout and portal.** Cookie session, owner only. Checkout is a subscription-mode Stripe Checkout Session. If `TrialEndsAt` is at least 48 hours ahead, the session's `trial_end` matches it so the customer is not billed twice for the same days. A shorter remaining trial is omitted and Checkout bills immediately, because Stripe rejects `trial_end` under 48 hours. The Customer Portal session is the only way to change card or cancel. Card data never touches the app.

**Webhooks.** `POST /api/stripe/webhook`. Not under `/api/v1`, so it is not an agent route and does not take an API key. The endpoint reads the raw body and accepts the event only after Stripe.net's signature check against `Saas:Stripe:WebhookSecret`. A missing or bad signature is 400. Handled types: `checkout.session.completed`, `customer.subscription.created`, `customer.subscription.updated`, `customer.subscription.deleted`, `invoice.paid`, `invoice.payment_failed`. Anything else is stored as `ignored` and returns 200. Status mapping:

- Stripe `trialing` → `trialing` (and refresh `TrialEndsAt` from the Stripe trial end).
- Stripe `active` → `active`.
- Stripe `past_due` → `past_due` (grace set once, as above).
- Stripe `canceled` → `canceled`.
- Stripe `unpaid` → `unpaid`.
- Stripe `incomplete` / `incomplete_expired` → `incomplete`. `incomplete_expired` does not delete the workspace.

Each handled change writes a `subscription_changed` audit row with the event id.

**Local testing.** Unit tests build a signed payload with the fake webhook secret and call the endpoint. They do not use a live Stripe account. `stripe-mock` in the local compose stack serves the outbound Checkout and Portal client. `stripe-mock` does not sign webhooks the way Stripe does, so signature tests stay in xUnit with a locally computed header.

## Security

**Headers, SaaS mode only.** HSTS and HTTPS redirection. `X-Content-Type-Options: nosniff`. `Referrer-Policy: strict-origin-when-cross-origin`. `X-Frame-Options: DENY`. `Permissions-Policy` disables camera, microphone, and geolocation. Content-Security-Policy is **report-only** in phase 1. Blazor Server's circuit script is easy to break with an enforced policy. An enforced policy waits until a local SaaS run shows a clean report.

**Cookies, SaaS mode only.** `SecurePolicy.Always`, except when `Saas:AllowInsecureLocalhost` is true. HttpOnly and SameSite Lax stay. Lax is what lets the browser send the session cookie on the top-level return from Stripe Checkout. The cookie name stays `budget.auth`. Personal mode does not change it.

`Saas:AllowInsecureLocalhost` is the local compose switch for plain `http://localhost`. Startup throws unless `Saas:PublicBaseUrl` is `http://localhost`, `http://127.0.0.1`, or `http://[::1]`, with an optional port. The same rule applies when `ASPNETCORE_ENVIRONMENT` is `Production`: the local compose file is allowed to set the switches because its public URL is loopback HTTP, and a Production task with any other public URL refuses to boot. When the switch is on, cookies use `SameAsRequest`, and HSTS and HTTPS redirection are skipped. Any other public URL, including an empty one, refuses to boot. Hosted tasks leave the switch false.

**Rate limits, SaaS mode only.** ASP.NET rate limiter. Auth endpoints (signup, login, verify, resend, forgot, reset): 10 requests per 10 minutes per IP, and 5 per hour per normalized email on signup, resend, and reset. API: 600 requests per minute per API key. Over the limit is 429 ProblemDetails with `Retry-After`. These numbers live in `Saas:RateLimits` so they can change without a code edit. They are not registered when the flag is off, so today's clients and today's tests see no new 429s. Feedback's own caps are untouched.

**Secrets.** The task reads database credentials, the Stripe secret key, the webhook secret, and the bootstrap admin password from environment variables that ECS injects from Secrets Manager. The app does not call Secrets Manager on each request. Terraform does not contain secret string literals. Values arrive from the operator's environment or from `budgetops secrets set`, which reads stdin or a file and does not write the value to logs, argv, or stdout. The state bucket is versioned, private, and encrypted. State still holds secret versions, so the bucket policy is limited to the operator role and the Terraform lock table.

**IAM.** Separate roles. No shared admin key on the task.

- **Task execution role.** Pull from the app's ECR repository, write to the app's log group, and `secretsmanager:GetSecretValue` on that environment's secret ARNs only.
- **Task role.** `ses:SendEmail` and `ses:SendRawEmail` for the verified identity only. No S3, no Secrets Manager, no RDS API.
- **Operator role** (what `budgetops` assumes). Push to that ECR repository, `ecs:RunTask` / `UpdateService` / `Describe*` on that cluster, `iam:PassRole` only for the two roles above, read that log group, `rds:CreateDBSnapshot` and `DescribeDBSnapshots` on that instance, `secretsmanager:PutSecretValue` and `DescribeSecret` on that environment's ARNs (not `GetSecretValue`), and Cost Explorer read. Staging and prod are different roles. The CLI refuses to run if the cluster name does not match `--env`.

RDS is not publicly accessible. Its security group allows 5432 only from the app security group. There is no bastion and no SSH. ECS Exec is off in phase 1.

## AWS topology

One account, two VPCs, two Terraform state keys. Region `us-east-1`. Names are prefixed `budget-staging-` and `budget-prod-`.

```
infra/
  bootstrap/                 # S3 state bucket + DynamoDB lock, local state, applied once
  modules/
    network/                 # VPC, subnets, routing, NAT, gateway endpoints, security groups
    ecr/
    alb/                     # ALB, target group, listeners, ACM
    ecs/                     # cluster, service, web task, migrate task, IAM
    rds/
    secrets/
    dns/                     # Route 53 records, including SES CNAMEs
    ses/
    observability/           # log groups, alarms, AWS Budget
  envs/staging/
  envs/prod/
```

**Bootstrap.** Versioned S3 bucket, public access blocked, SSE-S3, and a DynamoDB lock table. Local state for this module only. Every other module uses the S3 backend. No console resource is part of the design.

**Network.** Staging VPC `10.20.0.0/16`. Prod VPC `10.30.0.0/16`. Two availability zones, `us-east-1a` and `us-east-1b`. Each zone has a public `/24` and a private `/24`. Internet gateway on the public route tables. One NAT gateway in `us-east-1a`. Both private route tables send `0.0.0.0/0` to that NAT. Gateway VPC endpoints for S3 and DynamoDB on the private route tables (no hourly charge). No interface VPC endpoints in phase 1.

NAT trade-off. A second NAT, one per zone, is about $36.50 more per environment per month and keeps outbound alive if the first zone fails. Interface endpoints do not remove the NAT: the app still calls Stripe and SES on the public internet, and at the traffic assumed below a single endpoint costs more than the NAT data charge it would save. The single NAT is the phase-1 choice. While it is down, running tasks keep serving inbound traffic through the ALB, and tasks that need a new image pull, Stripe, or SES fail until the NAT zone is back. ECR layer downloads use the free S3 gateway endpoint when the pull path resolves layers to S3, which keeps those bytes off the NAT meter.

**Load balancer and compute.** ALB in both public subnets. HTTP :80 redirects to HTTPS :443. TLS 1.2+ policy `ELBSecurityPolicy-TLS13-1-2-2021-06`. Certificate is ACM, DNS-validated. Target group protocol HTTP, instance/task port 8080, health check `GET /healthz`, stickiness `lb_cookie` for 86400 seconds, deregistration delay 120 seconds. Access logs to a private encrypted bucket with a 30-day lifecycle.

ECS Fargate cluster per environment. Tasks in the private subnets, `assignPublicIp` false, so tasks do not pick up a public IPv4 charge. Linux x86, 0.5 vCPU, 1 GB memory, 20 GB ephemeral (the included amount). The image matches today's `mcr.microsoft.com/dotnet/aspnet:9.0` platform. ARM is a later saving, not the phase-1 default. Staging desired count 1. Prod desired count 2, minimum healthy 100 percent, maximum 200 percent, so the new task is healthy before the old one drains. Container port 8080. Log driver `awslogs`.

**Registry.** One ECR repository `budget-app`, scan on push, lifecycle policy keeps the last 20 images. Deploy tags are the git SHA. Tags are immutable except a moving `staging` / `prod` alias used by the rollback command's "previous revision", which points at a task definition revision, not at a moving tag.

**Database.** RDS PostgreSQL, encrypted with the AWS-managed key, storage gp3 20 GB, not publicly accessible, automated backups retained 7 days (point-in-time recovery included). Staging: `db.t4g.micro`, single-AZ, deletion protection off so a test environment can be destroyed. Prod: `db.t4g.small`, single-AZ, deletion protection on. Single-AZ is a cost choice: a failure is downtime until AWS recovers the instance or we restore a snapshot. Multi-AZ roughly doubles the instance line and is listed under the cost table as an add-on, not as the baseline. The engine major version is the newest RDS PostgreSQL in standard support that `PostgreSQLCompatibilityTests` pass against, preferring 16. Personal compose stays on `postgres:14-alpine`. The hosted database is empty at creation. It is not a restore of Matthew's volume.

**Email.** The app sends with the SES v2 API (`Saas:Email:Provider=Ses`) and the default AWS credential chain, which is the ECS task role. There is no SMTP username or password on that path, and message bodies are not logged. The hosted task sets `Saas__Email__Provider=Ses`, `Saas__Email__From`, and `Saas__Email__SesRegion`. `Saas__Email__ConfigurationSet` is optional. An empty provider still uses SMTP when `Saas:Smtp:Host` is set (Mailpit locally) and otherwise logs. SES domain identity in the same hosted zone, Easy DKIM (three CNAMEs), SPF and DMARC TXT records, and a custom MAIL FROM subdomain. The account starts in the SES sandbox. Production access is a Matthew action (see the plan). Until that is granted, SES only delivers to verified addresses.

**DNS.** One public hosted zone for the domain Matthew chooses. Alias records for the apex (prod) and `staging` to the two ALBs. No `/budget` prefix.

**Budgets and alarms.** One AWS Budget per environment (the first two budgets in an account are free), email at 80 percent and at 100 percent of the cap. Caps: staging $150, prod $250. Alarms: ALB target 5xx, unhealthy host count, ECS CPU above 80 percent for 5 minutes, RDS CPU above 80 percent, RDS free storage under 5 GB, RDS freeable memory under 100 MB. Alarm notifications go to the same email as the budget. The first ten standard CloudWatch alarms per account are in the ongoing free tier. This set stays inside it.

## Local development stack

`docker-compose.saas.yml`, compose project name `budget-saas-local`. It does not attach to the `budget_proxy` network, does not use host ports 8090 or 8091, and does not mount `budget-prod_*` or `budget-staging_*` volumes.

| Service | Image | Host port |
|---|---|---|
| App, `Saas:Enabled=true` | `Dockerfile.saas` (non-root, `HEALTHCHECK` on `/healthz`) | `127.0.0.1:8095` → 8080 |
| Postgres 16 | `postgres:16` | not published |
| Mailpit | `axllent/mailpit` | UI `127.0.0.1:8026` → 8025, SMTP only on the compose network |
| stripe-mock | `stripe/stripe-mock` | `127.0.0.1:12111` → 12111 |

The app's Stripe API base points at `http://stripe-mock:12111`. SMTP points at Mailpit. Secrets in that file are the fake values above. `Saas:MigrateOnStartup=true` for this one-container stack. Data-protection keys use the database, so the compose file does not need a key volume. Webhook signature tests still run in xUnit. `scripts/saas/send-test-webhook.ps1` signs a fixture with the fake local webhook secret and POSTs it to a localhost URL. It refuses any other host. The compose file sets `Saas:AllowInsecureLocalhost` so the browser and the smoke script can keep a session on plain HTTP. It also sets `Saas:RateLimits:AuthPermitLimit` to 100 so the smoke script can sign up two tenants and be run again inside the 10-minute window. The product default stays 10 per 10 minutes per IP. `Saas:LocalSmoke` registers `POST /api/local-smoke/api-key` for that script only: the caller must already be signed in with the cookie, an API key is rejected, and the route is absent from `/api/v1` and from the onboarding document. Startup throws if either switch is on without the loopback HTTP URL above. Driving the Blazor circuit to click "Create key" is not required.

Bring the stack up, prove it, and stop it:

```
docker compose -f docker-compose.saas.yml up -d --build
powershell -File scripts/saas/smoke-local.ps1
docker compose -f docker-compose.saas.yml down
```

`scripts/check-all.ps1` runs the xUnit suite and, when the file exists, `scripts/check-infra.ps1`.

`Dockerfile` and `docker-compose.yml` are the personal prod and staging build. Slice (c) does not modify them. The hosted image is `Dockerfile.saas`, and the local SaaS stack is `docker-compose.saas.yml` only. Personal volumes, the root process, and the file key ring stay as they are.

## Ops CLI

Python package at `ops/budgetops`. boto3. Credentials are the standard AWS chain (`AWS_PROFILE`, env vars, or a role). `--env staging|prod` is required on every command and selects the profile, the name prefix, and the region. The tool shells out to nothing that echoes secrets.

| Command | Behaviour |
|---|---|
| `status` | Service desired/running counts, task definition revision, target health, RDS status. |
| `deploy` | Build and push the image to ECR, run the migrate task, wait for exit 0, update the service, wait until the new tasks are healthy. |
| `rollback` | Point the service at the previous task definition revision and wait until healthy. Does not run `Down` migrations. |
| `logs` | Tail the service log group. |
| `db-snapshot` | Create a manual RDS snapshot. |
| `list-snapshots` | List snapshots for that instance. |
| `secrets set <name>` | Read the value from stdin or `--from-file`. Put it on the named secret. Do not print it. Optionally force a new deployment so tasks pick it up. |
| `scale <n>` | Set desired count. Refuses 0 unless `--yes` is passed. |
| `park` | Staging only. Sets ECS desired count to 0 and stops the RDS instance. Refuses `--env prod`. |
| `unpark` | Staging only. Starts the RDS instance, waits until it is available, then sets desired count to 1. |
| `cost` | Cost Explorer month-to-date for the environment's tag, unblended. |

Unit tests use moto. They assert the deploy call order and that `secrets set` does not put the secret value in captured stdout. They do not open a network connection.

The deploy runbook will live at `docs/saas/RUNBOOK.md` (slice e). It covers first apply, a normal deploy, a rollback, a snapshot restore into a new instance, secret rotation, and what to do when the migrate task exits non-zero (the service stays on the old image).

## Observability

CloudWatch log group per environment. Retention 30 days in staging and 90 days in prod. The app keeps its current ASP.NET logging. It does not log cookies, API keys, passwords, tokens, or Stripe signatures. A webhook log line includes the event id and the workspace id, not the body.

The alarms and the two budgets are the paging story in phase 1. There is no third-party APM. `/healthz` is the liveness signal ECS and the ALB already consume. A migrate-task failure is visible as a non-zero task exit in `budgetops deploy` and as a log stream in the same group.

## Backup and restore

Automated RDS backups, 7 days, point-in-time recovery, plus on-demand snapshots from `budgetops db-snapshot` before a risky deploy. Prod has deletion protection. Snapshots are encrypted with the instance key.

Restore is a new instance from a snapshot, then a secret update and a service roll. It is not an in-place overwrite. The runbook says to restore staging first when the snapshot is a prod copy, and to refuse a restore that would write into the personal Docker volumes. Those volumes are not in AWS and are out of scope. Matthew's existing `budget-prod-backup` sidecar is unrelated and must not be pointed at RDS.

The Dashboard JSON export remains the customer's own copy of their budget. It is not the disaster-recovery path.

## Monthly cost estimate

Assumptions: 730-hour month, us-east-1 on-demand, Linux x86 Fargate at $0.04048 per vCPU-hour and $0.004445 per GB-hour, one NAT at $0.045 per hour plus $0.045 per GB processed, public IPv4 at $0.005 per hour, ALB at $0.0225 per hour plus $0.008 per LCU-hour, RDS PostgreSQL `db.t4g.micro` at $0.016 per hour and `db.t4g.small` at $0.032 per hour, gp3 at $0.115 per GB-month, Secrets Manager at $0.40 per secret, log ingestion at $0.50 per GB. Traffic assumption: staging 5 GB through the NAT and about 0.5 LCU average; prod 20 GB through the NAT and about 1 LCU average; both under the 100 GB/month free tier for data transfer out to the internet. Four secrets per environment (database, Stripe secret, webhook secret, bootstrap password). Backup storage stays inside the free allocation equal to the database size. No interface endpoints. No Multi-AZ RDS. Tasks have no public IPv4.

### Per environment

| Line | Staging | Prod |
|---|---:|---:|
| NAT gateway hours | $32.85 | $32.85 |
| NAT public IPv4 | $3.65 | $3.65 |
| NAT data processed | $0.23 (5 GB) | $0.90 (20 GB) |
| ALB hours | $16.43 | $16.43 |
| ALB LCU | $2.92 | $5.84 |
| ALB public IPv4 (2 zones) | $7.30 | $7.30 |
| Fargate, 0.5 vCPU / 1 GB | $18.02 (1 task) | $36.04 (2 tasks) |
| RDS instance | $11.68 (t4g.micro) | $23.36 (t4g.small) |
| RDS gp3 20 GB | $2.30 | $2.30 |
| Secrets Manager (4) | $1.60 | $1.60 |
| CloudWatch logs | $0.50 (1 GB) | $2.65 (5 GB ingest + storage) |
| SES | $0.02 (~200 messages) | $0.20 (~2,000 messages) |
| **Environment total** | **$97.50** | **$133.12** |

### Shared by the account

| Line | Monthly |
|---|---:|
| Route 53 hosted zone | $0.50 |
| ECR, about 1 GB | $0.10 |
| S3 state bucket and ALB log bucket | $0.50 |
| DynamoDB lock table | $0.25 |
| CloudWatch alarms and two AWS Budgets | $0 (inside the free tiers) |
| **Shared total** | **$1.35** |

**Both environments, about $232 per month** before tax, support, and traffic growth. The NAT plus its IPv4 is about $37 of each environment. That is the line the single-NAT decision is buying down from about $73 (two NATs).

Add-ons, not in the totals:

| Add-on | Extra per month |
|---|---:|
| Second NAT in the other zone, per environment | about $36.50 plus its data |
| RDS Multi-AZ, staging micro | about $11.68 |
| RDS Multi-AZ, prod small | about $23.36 |
| One interface endpoint in two zones | about $14.60, and it still does not replace the NAT |

A Graviton (ARM) task at the same size is about 20 percent less compute. Phase 1 stays on x86 so `Dockerfile.saas` matches the aspnet image we already know how to build. The personal `Dockerfile` is not part of that image. Revisit ARM after the app is up.

### Cheaper staging

The baseline table above stays the running-staging estimate. Two optional ways to spend less, neither of which changes production.

**Park staging.** `budgetops park` sets the ECS desired count to 0 and stops RDS. `budgetops unpark` starts the database and puts one task back. AWS starts a stopped RDS instance on its own after **7 days**, so a parked database left alone begins charging the instance line again. Someone has to park it once more, or leave it running. While it is parked and idle, Fargate and the RDS instance hours drop off. What remains:

| Line that keeps billing | Monthly |
|---|---:|
| NAT gateway hours | $32.85 |
| NAT public IPv4 | $3.65 |
| ALB hours | $16.43 |
| ALB public IPv4 (2 zones) | $7.30 |
| RDS gp3 storage (20 GB, billed while stopped) | $2.30 |
| Secrets Manager (4) | $1.60 |
| **Parked staging** | **$64.13** |

NAT plus the ALB are about $60 of that. Parking does not remove them. Data-processing, LCU, and log lines are about zero with no traffic. Snapshots and the automated backup retention still exist. This is an operator action, not a Terraform default. Production has no park command.

**Staging without a NAT.** A staging-only variant puts the task in the public subnets with `assignPublicIp` true, and no NAT gateway. The task security group still allows port 8080 only from the ALB security group, not from the internet. Outbound traffic (image pulls, Stripe, SES) uses the internet gateway. Against the baseline staging total of $97.50, drop the NAT lines ($32.85 + $3.65 + $0.23) and add one task public IPv4 ($3.65). That staging total is about **$64.42** per month while it is running. Parked as well, the NAT lines are already gone, so the remaining fixed cost is the ALB ($23.73), storage ($2.30), and secrets ($1.60), about **$28**.

Trade-off. The task has a public address. A security-group mistake exposes the app port directly, and the instance is one hop from the internet instead of behind a private subnet. Production stays on private subnets and the single NAT. The Terraform flag for this variant defaults to off. The baseline table is the one to quote unless Matthew chooses the variant.
