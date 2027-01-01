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
| Domain | Registered somewhere Matthew controls. Prod creates the Route 53 zone. The registrar's name servers are switched to that zone. Lean does not turn on DNSSEC, so no DS record is required. Full prod does, and the DS record has to be published or validating resolvers fail the zone. |
| Alert email | Inbox for the budget and the alarms. Confirm the SNS subscription mail after apply. |
| Stripe | A real Stripe account is not required to apply infrastructure. It is required before a customer can pay. Price id, secret key, and webhook secret are set later. Use test-mode keys until go-live. |
| Legal | `/terms` and `/privacy` ship as DRAFT until Matthew reviews them. |
| SES production access | The account starts in the sandbox. Request production access before anyone but a verified address signs up. |
| Engine version | `db_engine_version` defaults to PostgreSQL 16.8. Re-check that RDS still offers that version before apply. |

Launch applies prod only, with `cost_profile` left at `lean` (about $64 per month; see the cost tables). Staging stays in the Terraform and is not created until `-var enabled=true`. Budget caps default to $100 for lean prod and $80 for lean staging, or $250 and $150 on `full`. They page. They do not stop resources. Trial length is 14 days and grace is 7 days until the variables change.

## 1. Bootstrap

From `infra/bootstrap`, with the admin profile. The state of this stack stays on disk.

```powershell
$env:AWS_PROFILE = "budget-admin"
terraform init
terraform apply -var "state_bucket_name=<globally-unique-name>"
```

The name must be at most 58 characters. The stack also creates `<name>-logs`. Outputs: `state_bucket_name`, `lock_table_name` (`budget-saas-tf-locks`), `region`.

Copy `terraform.tfstate` to a durable place. It is gitignored. It does not contain secret values. Losing it means importing the bucket and table, not recreating them.

## 2. Prod at launch, staging only for a test

Prod creates the ECR repository `budget-app`, the hosted zone, and the SES identity. Staging looks those up. Applying staging first fails, and a staging plan without `-var enabled=true` fails on purpose: staging is off by default.

Launch is prod, lean. Do not apply staging until you need a test environment.

For `infra/envs/prod` (and later for staging, if you are creating it):

```powershell
copy backend.hcl.example backend.hcl
copy terraform.tfvars.example terraform.tfvars
```

Edit `backend.hcl`: set `bucket` to the bootstrap output. Leave `key` as `prod/terraform.tfstate` or `staging/terraform.tfstate`. Do not write an account id into the file.

Edit `terraform.tfvars`: uncomment and set `domain`, `alert_email`, `image_tag`, and `operator_principal_arns`. `image_tag` is only the initial task definition. The first real image is pushed by `budgetops deploy`. Leave `stripe_price_id` empty until Stripe exists. Leave `cost_profile` commented so the default `lean` applies. Uncomment `cost_profile = "full"` only when you want the NAT, private tasks, two prod tasks, `db.t4g.small`, four secret containers, DNSSEC, and Performance Insights. `multi_az` stays false unless you accept the extra instance charge.

```powershell
terraform init -backend-config=backend.hcl
terraform apply
```

Prod outputs `name_servers`. Set those at the registrar. Lean does not enable DNSSEC, so do not publish a DS record. If you applied `cost_profile = "full"`, publish the DS record from `aws route53 get-dnssec --hosted-zone-id <zone>` before you rely on the domain, or validating resolvers will fail the zone. Full also keeps query logs for the zone in `us-east-1`.

Confirm the SNS subscription email. Until it is confirmed, alarms and the budget have nowhere to send mail.

The first apply can finish while ECS tasks are unhealthy. The repository is empty and the app secret has no value yet. That is expected. The service ignores later task-definition changes from Terraform so a deploy is not reverted. It does not ignore the desired count. Lean autoscaling can raise the count from 1 to 2 between applies; the next apply sets it back to 1 and the scaler may raise it again.

Staging, when you need it:

```powershell
terraform apply -var enabled=true
```

`parked` defaults to false, so the test stack comes up running. Lean staging has no NAT. After the test, destroy it (deletion protection is off and there is no final snapshot):

```powershell
terraform destroy
```

`terraform destroy` does not need `-var enabled=true`. If a future Terraform starts evaluating that guard during destroy, pass `-var enabled=true` on the destroy. Parking is the other option and is in section 10. A destroyed stack is $0. A parked lean stack is still about $27 per month because the load balancer stays up.

## 3. Set secrets

The operator role can `PutSecretValue` and cannot `GetSecretValue`. An admin reads the RDS-managed secret once, builds the connection string, and hands the value to `budgetops` on stdin. The CLI prints `updated secret <name>` and nothing else.

Lean (the default) has one app secret, `budget-{env}/app`. The JSON object has four keys. `budgetops secrets set app` replaces the whole document. It does not merge, because the operator cannot read the current value. A partial file wipes the keys you left out. Full keeps four containers and `secrets set <name>` replaces one of them.

| JSON key, or full secret name | Env var the task receives | Value |
|---|---|---|
| `database` | `ConnectionStrings__DefaultConnection` | Npgsql connection string below |
| `stripe-secret` | `Saas__Stripe__SecretKey` | Stripe secret key, test mode until go-live |
| `stripe-webhook` | `Saas__Stripe__WebhookSecret` | Webhook signing secret |
| `admin-bootstrap` | `ADMIN_BOOTSTRAP_PASSWORD` | First password for the hosted admin user |
| `data-encryption` | `DATA_ENCRYPTION_KEY` | Base64 of 32 random bytes. Encrypts Data Protection keys and sensitive columns. Generate with `openssl rand -base64 32`. |

```powershell
terraform output rds_endpoint
terraform output rds_master_user_secret_arn
```

With the admin profile, read that secret (Secrets Manager console or `aws secretsmanager get-secret-value`). Do not paste it into a shell that records history, and do not commit it. The database name and user are both `budget`. The string the app needs is:

```text
Host=<rds_endpoint>;Port=5432;Database=budget;Username=budget;Password=<from the RDS secret>;SSL Mode=Require
```

Write a JSON file outside the repo. Every value is a non-empty string. Do not commit the file.

```json
{
  "database": "Host=<rds_endpoint>;Port=5432;Database=budget;Username=budget;Password=<from the RDS secret>;SSL Mode=Require",
  "stripe-secret": "<stripe secret key>",
  "stripe-webhook": "<webhook signing secret>",
  "admin-bootstrap": "<first admin password>",
  "data-encryption": "<openssl rand -base64 32>"
}
```

```powershell
budgetops --env prod --profile budget-prod secrets set app --file C:\path\outside-the-repo\app.json
```

On `full`, set the four names instead of `app`:

```powershell
budgetops --env prod --profile budget-prod secrets set database --file C:\path\outside-the-repo\database.txt
budgetops --env prod --profile budget-prod secrets set admin-bootstrap --file C:\path\outside-the-repo\admin.txt
```

`--from-file` is the same option as `--file`. Stdin works when it is a pipe. A bare terminal is refused so the value is not typed into history. Delete the file after the put. Repeat for staging with staging's own endpoint and secret, and only after staging has been created. Prod and staging do not share secret values.

Stripe can wait until the Stripe account exists. On lean, the JSON still needs the two Stripe keys as strings (a placeholder is enough until payments work) because `secrets set app` requires all four keys. The app will not take payments until those values and `stripe_price_id` are real. Set the price id with `terraform apply -var stripe_price_id=price_...` (it is configuration, not a secret) or put it in `terraform.tfvars`.

Mail does not use an IAM user or an SMTP password. The task role may call `ses:SendEmail` and `ses:SendRawEmail` on the domain identity, only when the from address is `noreply@<domain>`. Both task definitions set `Saas__Email__Provider=Ses`, `Saas__Email__From` to that same address, and `Saas__Email__SesRegion` to the stack region. The task does not set an SMTP host, port, user, or password, and it does not set `Saas__LocalSmoke` or `Saas__AllowInsecureLocalhost`. Verification mail goes out through the SES API. In the sandbox it is delivered only to verified addresses.

## 4. First deploy

From the repo root, on a commit whose `Dockerfile.saas` is the image you want. The tag is `git rev-parse HEAD`.

```powershell
budgetops --env prod --profile budget-prod deploy
```

The command builds `Dockerfile.saas`, logs in to ECR with the password on stdin, pushes `budget-app:<sha>`, registers the migrate task with that image, runs it, and waits for exit 0. Only then does it register the web revision, update the service, and wait until the deployment is steady and the targets are healthy. A rolling deploy briefly runs a second task.

Launch has no staging stack. If you created one for a dress rehearsal, deploy that environment first, watch `budgetops --env staging logs --since 1h --follow`, then deploy prod and destroy or park staging.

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

If the snapshot is a copy of prod, restore it into staging first and point only staging's connection string at the new endpoint. Do not restore over prod until that staging copy has been checked. Never restore into Matthew's personal Docker volumes. Those volumes are not in AWS.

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

Wait until the new instance is available. An admin reads its master secret once, the same way as the first connection string. Then, as the operator, replace the lean JSON (all four keys, with the new connection string) or, on full, replace `database`:

```powershell
budgetops --env staging --profile budget-staging secrets set app --file C:\path\outside-the-repo\app.json --redeploy
```

`--redeploy` forces a new deployment so tasks read the new value. Leave the original instance in place until the new one is serving traffic. Deleting it is a separate decision, and prod's original instance has deletion protection on.

After a prod cutover, Terraform still describes the original identifier `budget-prod-postgres`. A restored instance with a new identifier will show up as drift. Import it or rename only with a planned change. Do not let an apply recreate the database to "fix" the identifier.

## 9. Rotate a secret

On lean, write a new JSON file with all four keys and replace the document. Leaving a key out deletes it. You cannot read the current document back with the operator role, so keep the file you last put, outside the repo, or have an admin read `budget-prod/app` once.

```powershell
budgetops --env prod --profile budget-prod secrets set app --file C:\path\outside-the-repo\app.json --redeploy
```

On full, one name replaces one container:

```powershell
budgetops --env prod --profile budget-prod secrets set stripe-webhook --file C:\path\outside-the-repo\webhook.txt --redeploy
```

`--redeploy` forces a new deployment so running tasks pick the value up. Rotating the RDS master password is an admin action in Secrets Manager (RDS owns that secret). Then put the new password into the connection string. The operator cannot read the old or the new value back.

## 10. Park staging, or destroy it

Prefer `terraform destroy` after a test. That drops staging to $0 (no deletion protection, no final snapshot). Park when you want the stack again the same day and will accept about $27 per month on lean while it is idle.

```powershell
budgetops --env staging --profile budget-staging park
budgetops --env staging --profile budget-staging unpark
```

Park registers the ECS scalable target at min 0 / max 0, sets the desired count to 0, then stops RDS. The order matters: a lean tracking policy would start a task again if the desired count hit 0 first. Unpark starts RDS, waits until it is available, registers min 1 / max 2, then sets the desired count to 1. Prod exits non-zero and does not call AWS.

`scale 0` without `--yes` is refused. `scale 0 --yes` on lean does not hold. The min-1 target starts a task again, and RDS stays running. Use `park`.

Terraform `parked=true` sets the desired count to 0 and, on lean, pins autoscaling at 0/0. It does not stop RDS. The next apply with `parked=false` (the default) sets the count back to 1 and overwrites a manual scale, including a park done only in the CLI. Unpark before that apply, or the tasks start against a stopped database. AWS starts a stopped database after 7 days, so a parked staging instance left alone starts billing the instance hours again. Park it again, destroy it, or leave it running.

Lean has no NAT, so a parked stack pays the load balancer, its two public IPv4 addresses, gp3 storage, and the two secrets. Full still pays the NAT as well, and park/unpark leave a scalable target that full Terraform does not manage. Deregister it after using the CLI on a full stack (the command is in the architecture cost section). See `docs/saas/ARCHITECTURE.md`.

## 11. Cost

Activate the cost allocation tag once per account, as an admin. Until it is active, `budgetops cost` can show zeros. Activation can take a day.

```powershell
aws ce update-cost-allocation-tags-status --cost-allocation-tags-status TagKey=Environment,Status=Active
budgetops --env prod --profile budget-prod cost
budgetops --env staging --profile budget-staging cost
```

The command is month-to-date unblended cost grouped by service, filtered on the tag `Environment`. The shared ECR repository is tagged prod because prod creates it. Charges with no `Environment` tag appear in neither total. The budgets email at 80% and at 100% of the cap ($100 lean prod, $250 full prod, $80 lean staging, $150 full staging, unless `budget_limit_usd` is set). The estimates in the architecture doc are not this number. Compare a real month with the pricing calculator before you treat $64 or $236 as the bill.

## 12. Incidents

| What you see | What to do |
|---|---|
| Alarm: unhealthy hosts or target 5xx | `budgetops status` and `budgetops logs --since 1h`. A bad deploy: `rollback`. A bad migration that already committed: service was not updated if the migrate task failed. If the new tasks are up and crashing, roll back, then check schema. |
| Alarm: ECS or RDS CPU | `status`. `scale` adds tasks. RDS class is a Terraform change (`db_instance_class`), not a CLI flag. |
| Alarm: RDS free storage under 5 GiB | Storage is 20 GiB gp3. Growing it is a Terraform change. Take a snapshot first. |
| Tasks never become healthy | Secrets empty, image missing, or the database security group. `/healthz` runs `SELECT 1` over HTTP on port 8080. The ALB allows a long idle timeout. A redirect on `/healthz` would mark tasks unhealthy. The app skips HTTPS redirect for that path. |
| Signup mail never arrives | SES sandbox: until production access, SES delivers only to verified addresses. Unconfirmed SNS is unrelated (that is alarms). Verify the recipient in SES, or wait for production access. There is no SMTP password to reset. |
| Domain does not resolve | Registrar still has the old name servers. On full, the DNSSEC DS record was not published. Lean does not use DNSSEC. |
| Budget mail | Confirm the SNS subscription. The budget does not stop new resources. |
| Wrong environment | The CLI will not touch a cluster whose name does not match `--env`. Use the staging profile for staging. |

Logs stay 14 days on lean, 30 days on full staging, and 90 days on full prod. There is no ECS Exec and no bastion.

## Personal stacks

Do not deploy Matthew's personal compose from this work. Personal startup still migrates on boot. A personal deploy needs Matthew's go-ahead even when a migration is additive.

## Uncertainties on the first real apply

- SES stays in the sandbox until production access is granted. The task sends as `noreply@<domain>` through the SES API. Do not add an SMTP user or a port 587 secret.
- PostgreSQL 16.8 may be retired. Change `db_engine_version` before apply if RDS rejects it.
- Blazor Server on 1 GB may still be tight. 0.5 GB was rejected because an out-of-memory kill is likely. A second task held by autoscaling is about $22 per month and is not in the $64 steady total.
- Public IPv4 is $0.005 per hour in this estimate. Confirm the price and the 0.25 LCU assumption in the AWS pricing calculator before apply.
- A stopped RDS instance starts itself after 7 days.
- Replacing the lean app secret overwrites every key. The operator cannot read the current JSON back.
- `unpark` on a full-profile staging stack registers a lean autoscaling target (min 1, max 2) that the next full apply does not delete. Deregister it.
- Cost numbers stay empty until the `Environment` allocation tag is active, which can take a day.
- DNSSEC is off on lean. Turning full on later requires the DS record at the registrar.
- LocalStack is a bootstrap probe, not a staging stack, and it is not the lean cost model. `scripts/check-infra.ps1` only attempts bootstrap there.
- The read-only root filesystem plus writable `/tmp` has not been booted against `Dockerfile.saas`. If the process needs another path, the task will crash-loop until that mount is added.
- A few IAM actions use `Resource *` because AWS requires it (`GetAuthorizationToken`, Cost Explorer, ELB describe, and `application-autoscaling:RegisterScalableTarget` on the staging operator). A real apply is the first check that `RegisterTaskDefinition` accepts the family ARNs used here.
