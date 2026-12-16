# Hosted Budget SaaS — phase 1 plan

Slice 0 is this document and `docs/saas/ARCHITECTURE.md`. No application code yet. Later slices land on `feature/saas` as separate commits. Nobody pushes, adds a remote, or merges to `master`. Matthew's personal compose projects are not a test target.

Phase 1 is local. The definition of done for the phase is: every slice's tests pass, `scripts/check-all.ps1` is green, and no AWS account or Stripe account was required. Phase 2 is Matthew applying the Terraform and turning on SES and Stripe. It is listed under "What still needs Matthew", not as a slice an agent can finish alone.

The order is a → b → c → d → e → f. (c) and (d) can proceed in parallel once (a) has the health endpoint and the migrate-only switch. (f) is last so the onboarding text describes the behaviour the earlier slices actually shipped.

Every slice keeps `Saas:Enabled` false by default. The full xUnit suite is run before each commit. Baseline at the start of this work: 734 passed, 9 skipped. New tests are allowed to raise the passed count. They are not allowed to add failures, and they are not allowed to require Docker, AWS, or a network except where the slice says so. `dotnet` is `C:\Program Files\dotnet\dotnet.exe`.

## (a) SaaS flag, signup, verification, reset, workspace provisioning

**Scope.** Configuration flag and the account lifecycle that turns a stranger into the owner of a new workspace. Billing is not in this slice. A new workspace gets `SubscriptionStatus = trialing` and a `TrialEndsAt`, so slice (b) has a row to gate, but nothing calls Stripe yet.

**Behaviour when the flag is off.** `/signup`, `/verify-email`, `/forgot-password`, `/reset-password`, `/terms`, and `/privacy` are not mapped (404). Login stays username and password, `SameAsRequest` cookies, no new rate limits, no audit writes, startup still migrates and still bootstraps `TheMallard`. `RequireUniqueEmail` stays false.

**Behaviour when the flag is on.** Signup creates a workspace and an unconfirmed owner, sends one verification message, and does not sign the user in. The response text is the same when the email already exists. Verification and reset use Identity's existing token providers (one-day lifetime). Login accepts email or username. Unconfirmed users cannot sign in. Password reset always shows the same "check your email" result. Auth rate limits from the architecture doc are on. Successful and failed logins, signups, verifications, and reset requests write `AuditEvents`. API key create and revoke on `/api-keys` write audit rows too. Keys are still created and revoked only on that page.

**Files.**

- `BudgetApp.Web/appsettings.json` — `Saas:Enabled` false, placeholder `TrialDays` 14, `GraceDays` 7, rate-limit numbers. No secrets.
- A `SaasOptions` binder in Web.
- `Program.cs` — read the flag. When it is on: secure cookies, HSTS and HTTPS redirect, the security headers (CSP report-only), the auth rate limiter, `GET /healthz`, and skip startup `Migrate()` unless `Saas:MigrateOnStartup` is true. `MigrateOnly=true` runs the existing baseline guard and `Migrate()`, then exits. When the flag is off, this file's observable behaviour stays as it is.
- Core port `ISaasAccountService` and `ITransactionalEmail`. Infrastructure implementations beside `UserAdministrationService`. SMTP sender for a configured host. No-op sender when the flag is off. Web Razor Pages for signup, verify, forgot, and reset call the port. They do not take a `UserManager` dependency beyond what `/login` already does for the actual sign-in.
- `ApplicationUser` is unchanged. The migration adds the workspace billing columns, `AuditEvents`, and `DataProtectionKeys`. Personal databases gain empty tables on their next startup migrate. That is additive, same as `AddApiKeys`.
- When the flag is on, data-protection keys persist to `DataProtectionKeys` and `DataProtection:KeysPath` is ignored.
- `/terms` and `/privacy`, flag on only, with a DRAFT banner and placeholder text.

**Tests.** xUnit, in-memory host, flag on and flag off in separate factories.

- Flag off: signup URL is 404, login still rejects a bad password with today's message, no `AuditEvents` row, `GET /healthz` can exist (it leaks nothing) or be absent. Prefer mapping `/healthz` in both modes. It does not change personal behaviour.
- Signup creates one workspace, sets the user as `OwnerUserId`, leaves `EmailConfirmed` false, and records `signup`.
- Duplicate email returns the same response and does not create a second user.
- Verification link confirms. A second use fails. Sign-in works only after confirmation.
- Reset flow sets a new password and the old one stops working. The token does not appear in the audit summary.
- Two signed-up workspaces: A's API key gets 404 for B's account, expense, and feedback ids, and A's key list does not contain B's keys. This extends the existing isolation tests rather than replacing them.
- A member still cannot create or revoke a key. `POST` and `DELETE /api/v1/api-keys` still return 403.
- Existing suite stays green, including `ApiOnboardingTests` (copy has not changed yet).

**Done.** Flag-off suite matches today's behaviour. Flag-on tests cover signup, verify, reset, audit redaction, and cross-workspace 404s. `GET /healthz` returns 200 with no tenant fields. One commit.

## (b) Stripe billing, entitlements, webhooks, admin page

**Scope.** The state machine in the architecture doc: local trial, Checkout, Customer Portal, signed idempotent webhooks, write gate, and a system-admin tenant page. No live Stripe account. Outbound calls go through a Core port `IBillingGateway` implemented in Infrastructure with Stripe.net. Tests use a fake gateway. Signature checks use Stripe.net's construct-event helper and `whsec_test_fake_budget_saas`.

**Files.**

- Migration `ProcessedStripeEvents` if it was not already in (a). Workspace columns from (a) are filled here.
- Infrastructure Stripe gateway. Web project does not reference Stripe.net. `LayeringTests` stays green.
- `POST /api/stripe/webhook`, raw body, signature required. Idempotency as specified (duplicate event id returns 200 and does not apply twice).
- Entitlement service used by an API endpoint filter and by a Blazor gate component. `GET` allowed. Mutating `/api/v1` returns 402 when gated, except `POST /api/v1/feedback`. Dashboard export still runs. Import, bank-transaction ingest, and API-key create do not. UI key revoke still runs. System admin bypasses the gate. API keys never count as system admin.
- Cookie pages for "start Checkout" and "open billing portal", owner only, flag on only.
- `/admin/tenants`, `AppPolicies.SystemAdmin` plus an in-page check, same shape as `/admin/feedback`. Lists workspaces, owner email, status, trial end, Stripe customer id. Actions: extend trial, and a manual status note. Both write `admin_action` audit rows. No API route for this page.
- `GET /api/v1/me` gains `subscriptionStatus` and `writesAllowed` only when the flag is on.

**Tests.**

- Each status in the state table allows or blocks writes as specified, including grace expiry and a `canceled` row that is still inside `CurrentPeriodEnd`.
- A gated workspace can `GET` an account and export, and receives 402 on `POST /api/v1/expenses`. Feedback POST still works until the existing caps.
- Webhook with a bad signature is 400 and writes nothing. A valid `invoice.payment_failed` sets `past_due` and `GraceUntil`. The same event id a second time does not move `GraceUntil`. A valid event for customer A does not change workspace B.
- A non-admin gets 403 on `/admin/tenants`. An API key gets 403 even if that user is the system admin in the UI.
- Flag off: no webhook route (404), no 402s, `me` has the same fields as today.
- Fake keys only. No test opens a socket to Stripe.

**Done.** State machine tests and the isolation test above are green. Admin page is unreachable without the system-admin claim. One commit.

## (c) Dockerfile and local SaaS compose stack

**Scope.** A production-shaped image and a compose file that runs the flag-on app against local Postgres, stripe-mock, and Mailpit. No collision with `budget-prod` or `budget-staging`.

**Files.**

- `Dockerfile.saas`. New file. Multi-stage, non-root `USER` (the image's `$APP_UID`), `HEALTHCHECK` against `http://127.0.0.1:8080/healthz`. Do not edit `Dockerfile`.
- Do not edit `docker-compose.yml`. Personal prod and staging keep building the current image as root, with the file key ring. Do not start that file.
- `docker-compose.saas.yml`. Project name `budget-saas-local`. Builds with `Dockerfile.saas`. Services and ports from the architecture doc (app 8095, Mailpit UI 8026, stripe-mock 12111, Postgres not published). `Saas__Enabled=true`, `Saas__MigrateOnStartup=true`, SMTP to Mailpit, Stripe base URL to stripe-mock, fake keys. No `budget_proxy` network. No volumes whose names start with `budget-prod` or `budget-staging`.

**Tests and checks.**

- `docker compose -p budget-saas-local -f docker-compose.saas.yml config` succeeds and the rendered ports are 8095, 8026, and 12111 only.
- Image builds. A container started from it answers `/healthz`. This is the one place this slice uses Docker. Tear the containers down without `-v` on any volume this slice did not create, and never prune.
- Do not run `docker compose` against `docker-compose.yml`, `docker-compose.backup.yml`, or the proxy file.
- Existing xUnit suite stays green.

**Done.** The config render shows the right project and ports. A local `up` gets `/healthz` 200 from port 8095 and Mailpit accepts a verification message from a signup. Document the exact commands and the result in the commit message body. One commit.

## (d) Terraform, static checks, LocalStack where it earns its keep

**Scope.** The `infra/` tree from the architecture doc, plus `scripts/check-all.ps1`. No AWS account. No `terraform apply` against real endpoints.

**Files.**

- `infra/bootstrap`, `infra/modules/*`, `infra/envs/staging`, `infra/envs/prod`, as specified. Backend blocks point at the bootstrap bucket. `terraform validate` is run with `-backend=false` so it does not need that bucket.
- Variables for domain, price id, and secret ARNs. No default that is a real key, account id, or Matthew's email. Examples use `example.com` and `sk_test_fake_budget_saas` only as comments, not as values that would be applied.
- IAM policies match the three roles in the architecture doc. Resource ARNs are scoped to the environment prefix.
- RDS, ALB stickiness, idle timeout 4000, S3 and DynamoDB gateway endpoints, budget alarms, SES identity and DNS records. `cost_profile` defaults to `lean` (no NAT, public tasks, one JSON app secret, `db.t4g.micro`, no DNSSEC, no Performance Insights key). `full` keeps one NAT, private tasks, four secret containers, and the prod DNSSEC key.
- Staging is defined and off by default (`enabled` false). Create it with `-var enabled=true`, then destroy it or park it. HTTPS redirection in the app skips `/healthz`.
- `scripts/check-all.ps1` runs, in order: the xUnit suite, `terraform fmt -check -recursive`, `terraform validate -backend=false` in bootstrap and both envs, tflint, checkov, and (after slice e) pytest. Tools that are not already on the machine run as `docker run --rm` with a `budget-saas-` name if a container name is required. The script does not start the personal stacks.

**LocalStack.** Free LocalStack is used for the bootstrap module only: S3 bucket and DynamoDB lock table, and a Secrets Manager put/get round trip that proves the secret name prefix. It is not used for ECS, Fargate, ALB, ACM, Route 53, RDS, or SES. Those resources are checked with `terraform validate`, tflint, and checkov. The plan does not pretend a LocalStack apply is a staging environment.

**Tests and checks.**

- `terraform fmt -check` is clean.
- `validate -backend=false` succeeds for bootstrap, staging, and prod. Terraform 1.9 `validate` does not accept `-var`. The default is lean. `terraform.tfvars.example` has a commented `cost_profile = "full"`.
- tflint and checkov pass, or each failure is fixed. A suppression needs a one-line reason in the same change. Do not suppress encryption, public-bucket, or open-security-group findings.
- LocalStack bootstrap apply runs against a `budget-saas-localstack` container on a host port that is not 8090, 8091, 8095, 8026, or 12111 (use 4566). Destroy that container at the end. Do not remove unrelated volumes.

**Done.** `scripts/check-all.ps1` runs the .NET suite and the Terraform checks. LocalStack has created and destroyed only the bootstrap resources this slice made. One commit (or two if the LocalStack harness is easier to review apart from the modules; keep them adjacent).

## (e) budgetops CLI, moto tests, runbook

**Scope.** `ops/budgetops` as specified in the architecture doc. Python 3, boto3, pytest, moto. `--env staging|prod` required.

**Files.**

- Package under `ops/budgetops` (`pyproject.toml`, `budgetops/` module, `tests/`).
- `docs/saas/RUNBOOK.md`. First-time apply (bootstrap, then the env), deploy, rollback, failed migration (service stays on the old task definition), snapshot and restore to a new instance, secret rotation through `secrets set`, the SES sandbox limitation, and parking staging (`park` / `unpark`, including the 7-day RDS auto-start). The runbook tells the operator to use the CLI rather than the console. Prod has no park command.
- `scripts/check-all.ps1` gains the pytest step.

**Tests.** moto, no network.

- `deploy` builds nothing in the unit test (the build function is injected). The AWS call order is push, run migrate task, wait exit 0, update service, wait stable. A migrate task that exits 1 does not call update service.
- `rollback` updates the service to the previous revision and does not call a migration API.
- `secrets set` reads stdin, calls `PutSecretValue`, and the captured stdout and logs do not contain the value.
- `scale 0` fails without `--yes`.
- `park` on prod exits non-zero and does not call AWS. `park` on staging sets the scalable target to min 0 / max 0, sets desired count to 0, then stops RDS. `unpark` starts RDS, then sets min 1 / max 2 and desired count to 1.
- `cost` calls Cost Explorer and prints the unblended total.
- A command whose cluster name does not match `--env` exits non-zero before any mutating call.
- `status`, `logs`, `db-snapshot`, and `list-snapshots` have one moto test each that asserts the right API and the right name prefix.

**Done.** `pytest` is green and is wired into `scripts/check-all.ps1`. The runbook matches the commands the tests exercise. One commit.

## (f) Onboarding document

**Scope.** `GET /api/v1/onboarding` teaches a new user's agent how the hosted app works, without leaking data, and without changing the personal-instance document.

**Files.**

- `OnboardingDocumentBuilder` (and the markdown renderer if a section needs a heading). When the flag is off, the document stays the one today's tests assert: same signup-free "ask the user to create a key at `/api-keys`" flow.
- When the flag is on, add a section that covers: create an account at `/signup`, verify email, the trial and the statuses, what 402 means, export while gated, billing is the user's Checkout and Portal (the agent never calls Stripe and never sees a card), and the API key is still created only by the signed-in owner at `/api-keys`. `POST` and `DELETE /api/v1/api-keys` stay 403 in the text.
- `GET /api/v1/me` fields added in (b) are described only in the flag-on document.
- No new `/api/v1` route in this slice. If a route was added earlier, `OnboardingCatalog` already has its row from that slice. The webhook is not a catalog row.
- `docs/API.md` gets a short pointer to the flag-on behaviour. It does not become a second copy of the onboarding document.

**Tests.**

- Flag off: existing `ApiOnboardingTests` pass unchanged, including the leak assertions.
- Flag on: anonymous JSON and markdown mention signup, verification, trial, 402, export, and `/api-keys`. They do not contain a workspace name, an email, a key, a `cus_` id, or a `bgt_` secret from a seeded tenant. A valid key still adds only `connection` (`keyValid`, `workspaceId`, `workspaceName`). An invalid key does not 401 and does not add `connection`.
- Catalog test still passes.

**Done.** Both flag states have tests. Anonymous onboarding leaks nothing in either state. One commit.

## What still needs Matthew

Phase 1 does not do any of these. The runbook should name them so the first real apply is a checklist.

| Item | Why it blocks hosted go-live |
|---|---|
| AWS account | Terraform apply, ECR, ECS, RDS, budgets. An IAM user or role for `budgetops`, not a root key. |
| Domain name | Route 53 zone, ACM validation, the public base URL in `Saas:PublicBaseUrl`. |
| Stripe account | Live and test mode products. The Price id that replaces the placeholder. Webhook endpoint and signing secret. |
| Pricing tiers | Phase 1 ships one placeholder code, `household`. Amounts, extra tiers, and annual price are a product decision. |
| Trial length and grace length | Placeholders are 14 days and 7 days. |
| Legal text | `/terms` and `/privacy` ship as **DRAFT**. They need Matthew's review before anyone is asked to accept them. |
| Support email | From address, MAIL FROM domain, and the address that receives budget alarms. |
| SES production access | The account starts in the sandbox and can only mail verified recipients. Production access is an AWS request. |
| Bootstrap password | `ADMIN_BOOTSTRAP_PASSWORD` for the hosted `TheMallard` admin, delivered through Secrets Manager, not through git. |
| Budget caps | Lean defaults are prod $100 and staging $80. Full defaults are prod $250 and staging $150. Matthew sets the numbers he wants paged on. The budget does not stop resources. |
| Engine choice confirmation | Re-check RDS PostgreSQL 16 (or whichever major the compatibility tests pass) and the price list before apply. |

Personal stacks do not need any of the above.

## Risks

**Personal image stays put.** `Dockerfile` and `docker-compose.yml` are what Matthew's prod and staging build. Slice (c) adds `Dockerfile.saas` and `docker-compose.saas.yml` and does not edit those two personal files. A change to the personal image would be a separate decision.

**Startup migrate on two tasks.** If hosted tasks migrated on boot, two tasks would race. The flag skips startup migrate and `budgetops deploy` runs one task. A manual `terraform apply` that rolls the service without the CLI would skip migrations. The runbook says the CLI is the deploy path. The service's task definition does not set `MigrateOnly`.

**Blazor and the ALB.** Stickiness pins a circuit to one task. A deploy drains with a 120-second delay, then those users reconnect. That is a visible blip, not data loss, as long as data-protection keys are in RDS. Getting the idle timeout or stickiness wrong looks like random sign-outs. Slice (c) cannot prove the ALB settings. They are review items on the Terraform, and a manual check on the first staging deploy.

**CSP.** An enforced Content-Security-Policy can blank a Blazor Server app. Phase 1 is report-only so the first deploy does not depend on a perfect policy.

**Email enumeration.** Signup and reset use one response for known and unknown emails. The verify resend path is the exception and sits behind the auth rate limit. If a later change returns Identity's "email already taken" string to the browser, that undoes it.

**Webhook idempotency.** Inserting the event id after the workspace update would double-apply on a retry. The design inserts first and deletes on failure. A test in slice (b) locks this in. Replaying an event must not push `GraceUntil` further out.

**Entitlement holes.** A new `POST` that forgets the filter would let a gated workspace write. The filter is on the `/api/v1` group, and the UI gate is a shared component, not a per-page copy. Slice (b)'s 402 test uses one mutating route. A later route added outside the group would bypass it. The onboarding catalog test does not catch that. Reviewers should check that new mutating routes hang off the gated group.

**Tenant query filters.** `AuditEvents`, `ProcessedStripeEvents`, and `Workspace` are not `IWorkspaceScoped`. A repository that lists them without an admin check would leak across tenants. Admin reads go through an explicit method, and there is no `/api/v1` audit route. A test that a normal user cannot resolve another workspace's audit row belongs in slice (a).

**Stripe-mock versus signatures.** stripe-mock does not produce Stripe's webhook signatures. Treating a green compose stack as proof of webhook verification would miss a broken signature check. Signature coverage stays in xUnit.

**LocalStack scope.** Applying the whole env to LocalStack free would fail or, worse, pass while skipping RDS and ECS. The plan limits LocalStack to bootstrap. A green LocalStack run is not a staging deploy.

**Cost drift.** Lean prod is about $64 a month because there is no NAT. The ALB and its two public IPv4 addresses are still about $25 of that with almost no traffic. A second task held by autoscaling is about $22 more. Full, with both environments up, is about $236. A second NAT, Multi-AZ RDS, or interface endpoints move it further. The budget pages. It does not stop resources. The line items are below and in `docs/saas/ARCHITECTURE.md`. Check the AWS pricing calculator before apply.

**SES sandbox.** Signup will look broken in a real account until production access is granted, because verification mail to a new customer will be rejected. The runbook says to verify Matthew's own address and complete one signup before asking anyone else to.

**Legal and pricing.** DRAFT terms and a placeholder price are not a launch. The admin page and the onboarding text should keep saying the price is configured, not quote a dollar amount the code invented.

**Personal database migrate needs a go-ahead.** Slices (a) and (b) migrations are additive: new tables, and new columns that are nullable or defaulted. They do not backfill, rename, or tighten an existing constraint, and flag-off behaviour does not change. They still run on Matthew's personal database the next time he deploys personal staging or prod (`make staging-restart` / `make prod-restart`), because those stacks call `Migrate()` on startup. Do not deploy the personal stacks as part of this work. A personal deploy needs Matthew's go-ahead even though the migration is additive. Review each `Up` method for that rule before merging.

**Secrets in logs and state.** `budgetops secrets set` and the webhook middleware are the two places a secret is in process memory. Tests assert stdout. Terraform does not write a secret version, so state does not hold the database password, the Stripe keys, or the bootstrap password. The state bucket is still private and versioned. Do not commit `*.tfvars` with values, and do not read `.env.prod` or `.env.staging` into the SaaS compose file. Lean `secrets set app` replaces the whole JSON document. It cannot merge, because the operator cannot read the current value.

## Launch cost

Same assumptions as the architecture cost section: 730-hour month, us-east-1 on-demand, prices listed there. Estimates, not a bill. Lean is the default and the number to quote. Staging is off until someone creates it.

### Lean prod, about $64

| Line | Monthly |
|---|---:|
| ALB hours | $16.43 |
| ALB LCU (0.25) | $1.46 |
| ALB public IPv4 ×2 | $7.30 |
| Fargate 0.5 vCPU / 1 GB ×1 | $18.02 |
| Task public IPv4 ×1 | $3.65 |
| RDS `db.t4g.micro` | $11.68 |
| gp3 20 GB | $2.30 |
| Secrets (JSON app + RDS master) | $0.80 |
| Logs, 1 GB, 14 days | $0.50 |
| Route 53 zone | $0.50 |
| ECR ~1 GB | $0.10 |
| S3 state and ALB logs | $0.50 |
| DynamoDB lock | $0.25 |
| SES ~200 messages | $0.02 |
| Budgets, 6 alarms, KMS | $0.00 |
| **Total** | **$63.51** |

A second steady task is +$21.67 (not in the total). A rolling deploy runs two tasks for a few minutes (about $0.02). `multi_az` on micro is +$11.68. No interface endpoints: one in two zones is about $14.60 and does not replace Stripe or SES. 0.5 GB tasks are a valid Fargate size and are not used; Blazor Server on 512 MiB is likely to OOM.

### Lean staging while it is up

Not in the launch total. Running: about **$62.16 per month**, **$0.085 per hour**, **$2.04 per day** (own ALB, one task and its IPv4, micro RDS, JSON secret, 1 GB of logs; shared zone and ECR already paid). Parked, no NAT, RDS stopped: about **$26.83 per month**, **$0.037 per hour**, **$0.88 per day** (ALB hours and two IPv4 addresses, gp3, two secrets). Destroyed: $0, plus any manual snapshot you keep. A stopped RDS starts itself after 7 days.

### Full, both environments, about $236

| Line | Staging | Prod |
|---|---:|---:|
| NAT hours + IPv4 + data | $36.73 | $37.40 |
| ALB hours + LCU + 2 IPv4 | $26.65 | $29.57 |
| Fargate 0.5 vCPU / 1 GB | $18.02 (1) | $36.04 (2) |
| RDS + gp3 20 GB | $13.98 (micro) | $25.66 (small) |
| Secrets (4 + RDS master) | $2.00 | $2.00 |
| Logs | $0.50 | $2.65 |
| SES | $0.02 | $0.20 |
| Performance Insights CMK | $1.00 | $1.00 |
| **Environment** | **$98.90** | **$134.52** |

Shared: Route 53 $0.50, ECR $0.10, S3 $0.50, DynamoDB $0.25, DNSSEC key $1.00. **$2.35.** 98.90 + 134.52 + 2.35 = 235.77. The old $232 figure omitted the RDS-managed secret, the two Performance Insights keys, and the DNSSEC key. Query logs are full-prod only and are not in that shared total.
