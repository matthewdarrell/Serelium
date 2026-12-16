# Hosted infrastructure

Terraform 1.9 and the AWS provider pinned to 6.75.0. Region `us-east-1`. Nothing here has been applied to a real account. `scripts/check-infra.ps1` runs fmt, validate, tflint, checkov, and the budgetops tests.

```
infra/
  bootstrap/     # state bucket + DynamoDB lock, local state, applied once
  modules/       # network, ecr, alb, ecs, rds, secrets, dns, ses, observability
  envs/staging/  # looks up ECR, the hosted zone, and SES
  envs/prod/     # creates ECR, the hosted zone, and SES
```

Apply order is bootstrap, then prod, then staging. Staging's data sources fail until prod has created the shared repository, zone, and email identity. The steps are in `docs/saas/RUNBOOK.md`.

## State and secrets

Bootstrap uses local state because it creates the remote backend. Copy `infra/bootstrap/terraform.tfstate` somewhere durable after apply. It holds bucket and table names, not secret strings.

`envs/staging/backend.hcl.example` and `envs/prod/backend.hcl.example` are the S3 backend. Copy each to `backend.hcl` (gitignored) and set the bucket name from the bootstrap output. There is no account id in those files.

`terraform.tfvars.example` is comments only, so it cannot be applied by mistake. Copy it to `terraform.tfvars` (gitignored) and set the domain, alert email, image tag, and operator principal ARNs. Do not put a real key in that file.

The secrets module creates four empty containers per environment: `budget-{env}/database`, `stripe-secret`, `stripe-webhook`, and `admin-bootstrap`. There is no `aws_secretsmanager_secret_version`. Values are set with `budgetops secrets set`. RDS uses `manage_master_user_password`, so the master password is not in Terraform state either.

## Names

| Resource | Staging | Prod |
|---|---|---|
| Prefix | `budget-staging-` | `budget-prod-` |
| VPC | `10.20.0.0/16` | `10.30.0.0/16` |
| Cluster / service | `budget-staging-cluster` / `budget-staging-web` | `budget-prod-cluster` / `budget-prod-web` |
| RDS | `budget-staging-postgres` | `budget-prod-postgres` |
| Log group | `/budget/staging/app` | `/budget/prod/app` |
| Operator role | `budget-staging-operator` | `budget-prod-operator` |
| ECR | shared `budget-app`, created by prod | same |

`budgetops` uses these names. It does not read Terraform state. `--cluster` must equal `budget-<env>-cluster`.

## What the stacks set

- One NAT in `us-east-1a`, plus S3 and DynamoDB gateway endpoints. Staging `omit_nat=true` drops the NAT and places tasks in the public subnets. Prod hardcodes that off. Default is the private-subnet baseline.
- ALB idle timeout 4000, `lb_cookie` stickiness 86400, `/healthz`, deregistration delay 120, HTTP redirects to HTTPS, TLS policy `ELBSecurityPolicy-TLS13-1-2-2021-06`.
- ECS Fargate, 0.5 vCPU, 1 GB, no extra ephemeral storage (the included 20 GB). Web service does not set `MigrateOnly`. The migrate task definition runs the same image with `MigrateOnly=true`. The service ignores `task_definition` drift so a CLI deploy is not rolled back. It does not ignore `desired_count`.
- Both containers use a read-only root filesystem and a writable `/tmp`. `DOTNET_EnableDiagnostics=0`.
- RDS PostgreSQL 16.8 (variable `db_engine_version`), encrypted, gp3 20 GB, single-AZ, backups 7 days, not public, `force_ssl` pending reboot. Deletion protection is on in prod and off in staging. Performance Insights uses a rotating CMK.
- Prod hosted zone: DNSSEC (asymmetric KMS key, name `budget_<domain_with_underscores>`) and query logs kept 365 days. Publish the DS record at the registrar.
- SES domain identity, Easy DKIM, SPF, DMARC, MAIL FROM `mail.<domain>`. The account starts in the sandbox.
- Budgets: staging $150, prod $250, email at 80% and 100%, filter `user:Environment$<env>`.
- Task execution role reads only this environment's four secret ARNs. Task role can `ses:SendEmail` / `ses:SendRawEmail` for `noreply@<domain>` and can write its log group. Operator role can push to ECR, run and update tasks on its cluster, pass only the two task roles, snapshot its database, put secret values (not read them), and read Cost Explorer. Staging's operator can also stop and start its database. Prod's cannot.

## Park and scale

`parked=true` on staging sets the ECS desired count to 0. It does not stop RDS. `budgetops park` does both. The next apply with `parked=false` sets the count back to `desired_count`, which overwrites `budgetops scale`. AWS starts a stopped RDS instance after 7 days.

## Checks that are skipped on purpose

Encryption, public-access-block, and the app/RDS security groups are not skipped. The skips that remain are cost or API-shape choices, and each one has a comment on the resource:

- SSE-S3 instead of a customer-managed key on buckets, ECR, app logs, and SNS. DNSSEC and Performance Insights do use a CMK.
- No cross-region replication, no WAF, no container insights, no RDS enhanced monitoring, single-AZ RDS, single NAT.
- Staging deletion protection off, so the test stack can be destroyed. Prod deletion protection stays on.
- Secret containers have no CMK and no automatic rotation. Rotation would need a Lambda and a second secret version, which this phase does not create.
- DynamoDB lock table uses an AWS-owned key. Point-in-time recovery is on.
- ALB port 80 is open to the world so HTTP can redirect to HTTPS. Port 8080 is only from the ALB security group.
- Checkov does not follow security group ids across modules, so it reports the ALB, app, and RDS groups as unattached. They are attached on the load balancer, the service network configuration, and the RDS instance.
- Operator `Resource *` is only `ecr:GetAuthorizationToken`, `ce:GetCostAndUsage`, and the ELB describe calls. AWS does not allow a resource ARN on those actions.

## Local checks

From the repo root:

```powershell
.\scripts\check-infra.ps1
```

Validate mounts the whole `infra/` tree. The environment modules live at `../../modules`.

LocalStack, when the script can start it, is only the bootstrap stack plus a Secrets Manager put/get of a dummy name. It is not a staging environment. A LocalStack failure is printed and does not fail the script. Dummy credentials are passed only into that container. The script pins `localstack/localstack:4.14.0`, the last Community image that starts without a LocalStack account. The `latest` tag exits unless `LOCALSTACK_AUTH_TOKEN` is set, and this repo does not use one.
