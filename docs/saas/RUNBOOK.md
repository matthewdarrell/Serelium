# Hosted Budget SaaS — runbook

Phase 1 built this locally. Nothing in this repo has called a real AWS account. This runbook is the first apply and the day-to-day operations after Matthew creates the account. Matthew's personal Docker stacks (`budget-prod` on port 8090, `budget-staging` on 8091, and `budget-prod-backup`) stay as they are. Do not point RDS, snapshots, or this CLI at those volumes.

The operator CLI is `budgetops` (`ops/budgetops`). Resource names are `budget-staging-*` and `budget-prod-*`. The CLI refuses to run when `--cluster` is not `budget-<env>-cluster`. Staging and prod are different IAM roles.

Install the CLI on the operator machine with Python 3.12:

```powershell
pip install -e .\ops\budgetops
budgetops --env staging --profile budget-staging status
```

Use an IAM role or an SSO profile. Do not put the root access key in a profile.

## What Matthew creates before the first apply

| Item | What to do |
|---|---|
| AWS account | A new account for the hosted product. Root user with MFA. No root access key. |
| Admin identity | IAM Identity Center or an admin IAM role for Terraform. This is the identity that applies stacks and reads the RDS-managed password once. It is not the role the tasks use. |
| Operator identity | A user or SSO role whose ARN is `operator_principal_arns`. It may assume `budget-prod-operator` and `budget-staging-operator` only. Profiles `budget-prod` and `budget-staging`. |
| Domain | Registered somewhere Matthew controls. Prod creates the Route 53 zone. The registrar's name servers are switched to that zone. |
| Alert email | Inbox for the budget and the alarms. Confirm the SNS subscription mail after apply. |
| Stripe | A real Stripe account is not required to apply infrastructure. It is required before a customer can pay. Price id, secret key, and webhook secret are set later. Use test-mode keys until go-live. |
| Legal | `/terms` and `/privacy` ship as DRAFT until Matthew reviews them. |
| SES production access | The account starts in the sandbox. Request production access before anyone but a verified address signs up. |
| Engine version | `db_engine_version` defaults to PostgreSQL 16.8. Re-check that RDS still offers that version before apply. |

Budget caps default to $150 staging and $250 prod. They page. They do not stop resources. Trial length is 14 days and grace is 7 days until the variables change.

## 1. Bootstrap

From `infra/bootstrap`, with the admin profile. The state of this stack stays on disk.

```powershell
$env:AWS_PROFILE = "budget-admin"
terraform init
terraform apply -var "state_bucket_name=<globally-unique-name>"
```

The name must be at most 58 characters. The stack also creates `<name>-logs`. Outputs: `state_bucket_name`, `lock_table_name` (`budget-saas-tf-locks`), `region`.

Copy `terraform.tfstate` to a durable place. It is gitignored. It does not contain secret values. Losing it means importing the bucket and table, not recreating them.

## 2. Prod, then staging

Prod creates the ECR repository `budget-app`, the hosted zone, and the SES identity. Staging looks those up. Applying staging first fails.

For each of `infra/envs/prod` and `infra/envs/staging`:

```powershell
copy backend.hcl.example backend.hcl
copy terraform.tfvars.example terraform.tfvars
```

Edit `backend.hcl`: set `bucket` to the bootstrap output. Leave `key` as `prod/terraform.tfstate` or `staging/terraform.tfstate`. Do not write an account id into the file.

Edit `terraform.tfvars`: uncomment and set `domain`, `alert_email`, `image_tag`, and `operator_principal_arns`. `image_tag` is only the initial task definition. The first real image is pushed by `budgetops deploy`. Leave `stripe_price_id` empty until Stripe exists.

```powershell
terraform init -backend-config=backend.hcl
terraform apply
```

Prod outputs `name_servers`. Set those at the registrar. Prod also turns on DNSSEC. Publish the DS record from `aws route53 get-dnssec --hosted-zone-id <zone>` at the registrar before you rely on the domain, or validating resolvers will fail the zone. Query logs for the zone are in `us-east-1`.

Confirm the SNS subscription email. Until it is confirmed, alarms and the budget have nowhere to send mail.

The first apply can finish while ECS tasks are unhealthy. The repository is empty and the four app secrets have no value yet. That is expected. The service ignores later task-definition changes from Terraform so a deploy is not reverted. It does not ignore the desired count.

Staging only: `omit_nat` defaults to false (private subnets, one NAT). `parked` defaults to false. Leave both off for the first apply.

## 3. Set secrets

The operator role can `PutSecretValue` and cannot `GetSecretValue`. An admin reads the RDS-managed secret once, builds the connection string, and hands the value to `budgetops` on stdin. The CLI prints `updated secret <name>` and nothing else.

Secret names, one environment at a time:

| Name | Env var the task receives | Value |
|---|---|---|
| `database` | `ConnectionStrings__DefaultConnection` | Npgsql connection string below |
| `stripe-secret` | `Saas__Stripe__SecretKey` | Stripe secret key, test mode until go-live |
| `stripe-webhook` | `Saas__Stripe__WebhookSecret` | Webhook signing secret |
| `admin-bootstrap` | `ADMIN_BOOTSTRAP_PASSWORD` | First password for the hosted admin user |

```powershell
terraform output rds_endpoint
terraform output rds_master_user_secret_arn
```

With the admin profile, read that secret (Secrets Manager console or `aws secretsmanager get-secret-value`). Do not paste it into a shell that records history, and do not commit it. The database name and user are both `budget`. The string the app needs is:

```text
Host=<rds_endpoint>;Port=5432;Database=budget;Username=budget;Password=<from the RDS secret>;SSL Mode=Require
```

Write it to a file outside the repo, then:

```powershell
budgetops --env prod --profile budget-prod secrets set database --file C:\path\outside-the-repo\database.txt
budgetops --env prod --profile budget-prod secrets set admin-bootstrap --file C:\path\outside-the-repo\admin.txt
```

`--from-file` is the same option. Stdin works when it is a pipe. A bare terminal is refused so the value is not typed into history. Delete the files after the put. Repeat for staging with staging's own endpoint and secret. Prod and staging do not share secret values.

Stripe can wait until the Stripe account exists. The app will not take payments until those two secrets and `stripe_price_id` are set. Set the price id with `terraform apply -var stripe_price_id=price_...` (it is configuration, not a secret) or put it in `terraform.tfvars`.

There is no SMTP password secret. The task is configured to send mail through `email-smtp.us-east-1.amazonaws.com:587` as `noreply@<domain>`, and the task role may call `ses:SendEmail`. The current app sends SMTP, which needs SMTP credentials. Those credentials are not in this stack. See the uncertainties at the end before expecting verification mail to flow.

## 4. First deploy

From the repo root, on a commit whose `Dockerfile.saas` is the image you want. The tag is `git rev-parse HEAD`.

```powershell
budgetops --env staging --profile budget-staging deploy
```

The command builds `Dockerfile.saas`, logs in to ECR with the password on stdin, pushes `budget-app:<sha>`, registers the migrate task with that image, runs it, and waits for exit 0. Only then does it register the web revision, update the service, and wait until the deployment is steady and the targets are healthy.

Do staging first. Watch `budgetops --env staging logs --since 1h --follow`. Then prod:

```powershell
budgetops --env prod --profile budget-prod deploy
```

`status` shows desired, running, revision, healthy targets, and RDS status.

## 5. Routine deploy

Same `deploy` command. Take a snapshot first when the migration is risky:

```powershell
budgetops --env prod --profile budget-prod db-snapshot
budgetops --env prod --profile budget-prod deploy
```

`list-snapshots` lists that instance's snapshots.

## 6. Rollback

```powershell
budgetops --env prod --profile budget-prod rollback
```

This points the service at the previous task definition revision and waits until it is healthy. It does not run a down migration. If the new migration already changed the schema, the old image may fail against the new schema. Restore a snapshot (below) when the schema move cannot be rolled back by the old code.

The first revision has no previous revision. The command exits non-zero and leaves the service where it is.

## 7. Failed migration

If the migrate task exits non-zero, `deploy` stops and does not call `UpdateService`. The running service stays on the old task definition. Fix the migration, commit, and deploy again. Read the migrate stream with `budgetops logs`.

## 8. Restore from a snapshot

Restore is a new RDS instance. It is not an in-place overwrite. The operator role can create and list snapshots. It cannot call `RestoreDBInstanceFromDBSnapshot`. An admin does the restore.

If the snapshot is a copy of prod, restore it into staging first and point only staging's `database` secret at the new endpoint. Do not restore over prod until that staging copy has been checked. Never restore into Matthew's personal Docker volumes. Those volumes are not in AWS.

```powershell
aws rds restore-db-instance-from-db-snapshot `
  --db-instance-identifier budget-staging-postgres-restore-YYYYMMDD `
  --db-snapshot-identifier <snapshot-id> `
  --db-instance-class db.t4g.micro `
  --db-subnet-group-name budget-staging-db `
  --vpc-security-group-ids <staging RDS security group> `
  --no-publicly-accessible `
  --no-multi-az
```

Wait until the new instance is available. An admin reads its master secret once, the same way as the first connection string. Then, as the operator:

```powershell
budgetops --env staging --profile budget-staging secrets set database --file C:\path\outside-the-repo\database.txt --redeploy
```

`--redeploy` forces a new deployment so tasks read the new value. Leave the original instance in place until the new one is serving traffic. Deleting it is a separate decision, and prod's original instance has deletion protection on.

After a prod cutover, Terraform still describes the original identifier `budget-prod-postgres`. A restored instance with a new identifier will show up as drift. Import it or rename only with a planned change. Do not let an apply recreate the database to "fix" the identifier.

## 9. Rotate a secret

Write the new value the same way, with `--redeploy` so running tasks pick it up:

```powershell
budgetops --env prod --profile budget-prod secrets set stripe-webhook --file C:\path\outside-the-repo\webhook.txt --redeploy
```

Rotating the RDS master password is an admin action in Secrets Manager (RDS owns that secret). Then update `database` to the new password. The operator cannot read the old or the new value back.

## 10. Park staging

```powershell
budgetops --env staging --profile budget-staging park
budgetops --env staging --profile budget-staging unpark
```

Park sets the desired count to 0 and then stops RDS. Unpark starts RDS, waits until it is available, then sets the desired count to 1. Prod exits non-zero and does not call AWS.

`scale 0` without `--yes` is refused. `scale 0 --yes` stops tasks and leaves RDS running.

Terraform `parked=true` only sets the desired count. It does not stop RDS. The next apply with `parked=false` sets the count back to `desired_count` and overwrites a manual scale. AWS starts a stopped database after 7 days, so a parked staging instance left alone starts billing the instance hours again. Park it again, or leave it running.

While parked, the NAT gateway and the load balancer still bill. See the cost section in `docs/saas/ARCHITECTURE.md`.

## 11. Cost

Activate the cost allocation tag once per account, as an admin. Until it is active, `budgetops cost` can show zeros. Activation can take a day.

```powershell
aws ce update-cost-allocation-tags-status --cost-allocation-tags-status TagKey=Environment,Status=Active
budgetops --env prod --profile budget-prod cost
budgetops --env staging --profile budget-staging cost
```

The command is month-to-date unblended cost grouped by service, filtered on the tag `Environment`. The shared ECR repository is tagged prod because prod creates it. Charges with no `Environment` tag appear in neither total. The budgets email at 80% and at 100% of $150 and $250.

## 12. Incidents

| What you see | What to do |
|---|---|
| Alarm: unhealthy hosts or target 5xx | `budgetops status` and `budgetops logs --since 1h`. A bad deploy: `rollback`. A bad migration that already committed: service was not updated if the migrate task failed. If the new tasks are up and crashing, roll back, then check schema. |
| Alarm: ECS or RDS CPU | `status`. `scale` adds tasks. RDS class is a Terraform change (`db_instance_class`), not a CLI flag. |
| Alarm: RDS free storage under 5 GiB | Storage is 20 GiB gp3. Growing it is a Terraform change. Take a snapshot first. |
| Tasks never become healthy | Secrets empty, image missing, or the database security group. `/healthz` runs `SELECT 1` over HTTP on port 8080. The ALB allows a long idle timeout. A redirect on `/healthz` would mark tasks unhealthy. The app skips HTTPS redirect for that path. |
| Signup mail never arrives | SES sandbox, unconfirmed SNS is unrelated (that is alarms). Verify the recipient in SES, or wait for production access. Also see the SMTP note below. |
| Domain does not resolve | Registrar still has the old name servers, or DNSSEC DS was not published. |
| Budget mail | Confirm the SNS subscription. The budget does not stop new resources. |
| Wrong environment | The CLI will not touch a cluster whose name does not match `--env`. Use the staging profile for staging. |

Logs stay 30 days in staging and 90 days in prod. There is no ECS Exec and no bastion.

## Personal stacks

Do not deploy Matthew's personal compose from this work. Personal startup still migrates on boot. A personal deploy needs Matthew's go-ahead even when a migration is additive.

## Uncertainties on the first real apply

- The app sends SMTP. The task role allows the SES API, and there is no fifth app secret for an SMTP password. Verification mail may not send until the app can use SES or an SMTP secret is added on purpose.
- PostgreSQL 16.8 may be retired. Change `db_engine_version` before apply if RDS rejects it.
- The read-only root filesystem plus writable `/tmp` has not been booted against `Dockerfile.saas`. If the process needs another path, the task will crash-loop until that mount is added.
- A few IAM actions use `Resource *` because AWS requires it (`GetAuthorizationToken`, Cost Explorer, ELB describe). A real apply is the first check that `RegisterTaskDefinition` accepts the family ARNs used here.
- Cost numbers stay incomplete until the `Environment` allocation tag is active.
- LocalStack is not a staging environment. `scripts/check-infra.ps1` only attempts bootstrap there.
