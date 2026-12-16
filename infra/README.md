# Hosted infrastructure

Terraform 1.9 and the AWS provider pinned to 6.75.0. Region `us-east-1`. Nothing here has been applied to a real account. `scripts/check-infra.ps1` runs fmt, validate, tflint, checkov, and the budgetops tests.

```
infra/
  bootstrap/     # state bucket + DynamoDB lock, local state, applied once
  modules/       # network, ecr, alb, ecs, rds, secrets, dns, ses, observability
  envs/staging/  # looks up ECR, the hosted zone, and SES
  envs/prod/     # creates ECR, the hosted zone, and SES
```

Apply order is bootstrap, then prod. Staging is off until `-var enabled=true`, and its data sources fail until prod has created the shared repository, zone, and email identity. The steps are in `docs/saas/RUNBOOK.md`. `cost_profile` defaults to `lean`. `full` is the previous NAT design. Both are comments in `terraform.tfvars.example`.

## State and secrets

Bootstrap uses local state because it creates the remote backend. Copy `infra/bootstrap/terraform.tfstate` somewhere durable after apply. It holds bucket and table names, not secret strings.

`envs/staging/backend.hcl.example` and `envs/prod/backend.hcl.example` are the S3 backend. Copy each to `backend.hcl` (gitignored) and set the bucket name from the bootstrap output. There is no account id in those files.

`terraform.tfvars.example` is comments only, so it cannot be applied by mistake. Copy it to `terraform.tfvars` (gitignored) and set the domain, alert email, image tag, and operator principal ARNs. Do not put a real key in that file.

Lean creates one empty secret per environment, `budget-{env}/app`, a JSON object with keys `database`, `stripe-secret`, `stripe-webhook`, and `admin-bootstrap`. Full creates those four names as separate containers. There is no `aws_secretsmanager_secret_version`. Values are set with `budgetops secrets set`. RDS uses `manage_master_user_password`, so the master password is a separate secret and is not in Terraform state either.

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

`cost_profile` is `lean` or `full`. The default is `lean`.

- Lean: no NAT. Tasks in the public subnets with `assignPublicIp` true. Ingress on 8080 is only from the load balancer security group. Full: one NAT in `us-east-1a`, tasks in the private subnets, `assignPublicIp` false. S3 and DynamoDB gateway endpoints are on the private and public route tables. No interface endpoints.
- ALB idle timeout 4000, `lb_cookie` stickiness 86400, `/healthz`, deregistration delay 120, HTTP redirects to HTTPS, TLS policy `ELBSecurityPolicy-TLS13-1-2-2021-06`.
- ECS Fargate, 0.5 vCPU, 1 GB in both profiles (512 MiB is too small for .NET 9 Blazor Server). No extra ephemeral storage. Lean prod runs 1 task and autoscales to 2 on CPU (target 70). Full prod runs 2 with no autoscaling. A rolling deploy briefly runs 2 tasks. The web service does not set `MigrateOnly`. The migrate task runs the same image with `MigrateOnly=true`. The service ignores `task_definition` drift. It does not ignore `desired_count`. The web and migrate tasks set `Saas__Email__Provider=Ses`, `Saas__Email__From` to `noreply@<domain>` (the same address as the `ses:FromAddress` condition), and `Saas__Email__SesRegion` to the stack region. The task does not set an SMTP host, port, user, or password, and it does not set `Saas__LocalSmoke` or `Saas__AllowInsecureLocalhost`.
- Both containers use a read-only root filesystem and a writable `/tmp`. `DOTNET_EnableDiagnostics=0`.
- RDS PostgreSQL 16.8 (variable `db_engine_version`), encrypted with the AWS-managed key, gp3 20 GB, backups 7 days, not public, `force_ssl` pending reboot. Lean uses `db.t4g.micro`. Full prod defaults to `db.t4g.small`. `multi_az` defaults to false. Deletion protection is on in prod and off in staging. Performance Insights and its CMK are off in lean and on in full.
- Prod hosted zone. DNSSEC (asymmetric KMS key, name `budget_<domain_with_underscores>`) and 365-day query logs are full only. Lean does not need a DS record.
- SES domain identity, Easy DKIM, SPF, DMARC, MAIL FROM `mail.<domain>`. The task role sends with the SES API. The account starts in the sandbox.
- Budgets email at 80% and 100%, filter `user:Environment$<env>`. Null `budget_limit_usd` uses lean prod $100, full prod $250, lean staging $80, full staging $150.
- Task execution role reads only this environment's app secret ARN (one in lean, four in full). The IAM ARN is the bare secret ARN, not the `arn:json-key::` value ECS uses. Task role can `ses:SendEmail` / `ses:SendRawEmail` for `noreply@<domain>` and can write its log group. Operator role can push to ECR, run and update tasks on its cluster, pass only the two task roles, snapshot its database, put secret values (not read them), and read Cost Explorer. Staging's operator can also stop and start its database and register the scalable target. Prod's cannot.

## Park and scale

Staging is not created until `enabled=true`. After a test, `terraform destroy` removes it. `parked=true` sets the ECS desired count to 0 and, on lean, pins autoscaling at 0/0. It does not stop RDS. `budgetops park` does both, and it registers the scalable target before it sets the count. The next apply with `parked=false` sets the count back to 1 on lean, which overwrites `budgetops scale`. AWS starts a stopped RDS instance after 7 days. Prod has no park flag.

## Checks that are skipped on purpose

Encryption, public-access-block, and the app/RDS security groups are not skipped. The skips that remain are cost or API-shape choices, and each one has a comment on the resource:

- SSE-S3 or an AWS-managed key instead of a customer-managed key on buckets, ECR, app logs, SNS, and (in lean) secrets and RDS. DNSSEC and Performance Insights use a CMK only when `cost_profile` is `full`.
- Public-IP tasks in lean (`CKV_AWS_333`). Ingress on 8080 is only from the load balancer. The check is skipped on the ECS service with that reason. Full sets `assign_public_ip` false.
- DNSSEC and query logs (`CKV2_AWS_38`, `CKV2_AWS_39`) are skipped on the zone because lean leaves them off. The resources still exist in the full branch.
- Performance Insights off in lean (`CKV_AWS_353`, `CKV_AWS_354`). The 7-day AWS-managed tier would be $0. Lean leaves it off so there is no extra key.
- No cross-region replication, no WAF, no container insights, no RDS enhanced monitoring, single-AZ RDS, single NAT.
- Staging deletion protection off, so the test stack can be destroyed. Prod deletion protection stays on.
- Secret containers have no CMK and no automatic rotation. Rotation would need a Lambda and a second secret version, which this phase does not create.
- DynamoDB lock table uses an AWS-owned key. Point-in-time recovery is on.
- ALB port 80 is open to the world so HTTP can redirect to HTTPS. Port 8080 is only from the ALB security group.
- Checkov does not follow security group ids across modules, so it reports the ALB, app, and RDS groups as unattached. They are attached on the load balancer, the service network configuration, and the RDS instance.
- Operator `Resource *` is `ecr:GetAuthorizationToken`, `ce:GetCostAndUsage`, the ELB describe calls, and (staging only) `application-autoscaling:RegisterScalableTarget`. AWS does not allow a resource ARN on those actions.

## Local checks

From the repo root:

```powershell
.\scripts\check-infra.ps1
```

Validate mounts the whole `infra/` tree. The environment modules live at `../../modules`. `terraform validate` in 1.9 does not accept `-var`. The default configuration is lean. The commented `cost_profile = "full"` line in each `terraform.tfvars.example` is the plan-free record of the other profile. Both branches are in the configuration validate parses.

LocalStack, when the script can start it, is only the bootstrap stack plus a Secrets Manager put/get of a dummy name. It is not a staging environment. A LocalStack failure is printed and does not fail the script. Dummy credentials are passed only into that container. The script pins `localstack/localstack:4.14.0`, the last Community image that starts without a LocalStack account. The `latest` tag exits unless `LOCALSTACK_AUTH_TOKEN` is set, and this repo does not use one.
