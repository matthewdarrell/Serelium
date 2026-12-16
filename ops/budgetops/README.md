# budgetops

Operator CLI for the hosted Budget SaaS. It talks to AWS with boto3 and the standard credential chain (`--profile`, `AWS_PROFILE`, or env vars). It does not read `.env` files and it never prints a secret value.

Python 3.12. From this directory:

```bash
pip install -e .
budgetops --env staging status
```

## Flags

| Flag | Meaning |
|---|---|
| `--env staging\|prod` | Required. Selects the name prefix. |
| `--profile` | AWS shared-config profile. |
| `--region` | Default `us-east-1`. |
| `--cluster` | Optional override. Must be `budget-<env>-cluster` or the command exits before any AWS or Docker call. |

Staging and prod are different operator roles. A profile pointed at the wrong cluster is refused.

## Resource names

The CLI uses this convention, which matches the Terraform outputs. It does not need a local state file.

| Resource | Name |
|---|---|
| ECS cluster | `budget-{env}-cluster` |
| ECS service | `budget-{env}-web` |
| Web task family | `budget-{env}-web` |
| Migrate task family | `budget-{env}-migrate` |
| Log group | `/budget/{env}/app` |
| RDS instance | `budget-{env}-postgres` |
| Target group | `budget-{env}-web` |
| ECR repository | `budget-app` (shared, created by prod) |
| App secret, lean | `budget-{env}/app` (JSON keys `database`, `stripe-secret`, `stripe-webhook`, `admin-bootstrap`) |
| App secrets, full | `budget-{env}/database`, `stripe-secret`, `stripe-webhook`, `admin-bootstrap` |

`budgetops secrets set` accepts `app` and those four names. `app` replaces the whole JSON document and does not merge. The RDS master password is a separate secret that RDS manages. The operator role cannot call `GetSecretValue`. An admin identity reads that one secret when building the database connection string. See `docs/saas/RUNBOOK.md`. The CLI never sets `Saas__LocalSmoke` or `Saas__AllowInsecureLocalhost`.

## Commands

| Command | What it does |
|---|---|
| `status` | Desired and running counts, task revision, healthy targets, RDS status. |
| `deploy` | `docker build -f Dockerfile.saas`, ECR login (password on stdin only), push `budget-app:<git sha>`, register and run the migrate task, wait for exit 0, register the web revision, update the service, wait until it is steady and targets are healthy. |
| `rollback` | Point the service at the previous task definition revision. Does not run a migration. |
| `logs --since 1h [--follow]` | Tail `/budget/{env}/app`. `--since` is `30m`, `2h`, `1d`, or an ISO timestamp. |
| `db-snapshot` | Manual snapshot `budget-{env}-manual-<utc timestamp>`. |
| `list-snapshots` | Snapshots for this environment's instance. |
| `secrets set NAME [--file PATH]` | Value from stdin or `--file` / `--from-file`. One trailing newline is removed. Nothing is echoed. `app` must be a JSON object with the four non-empty string keys; a parse error does not include the document. `--redeploy` forces a new deployment. |
| `scale N` | Set the desired count. `scale 0` is refused unless `--yes` is passed. On lean, autoscaling moves the count back into min 1 / max 2. Use `park` to hold staging at zero. |
| `park` / `unpark` | Staging only. Park registers the scalable target at min 0 / max 0, sets the desired count to 0, then stops RDS. Unpark starts RDS, waits until it is available, registers min 1 / max 2, then sets the desired count to 1. Prod exits non-zero and makes no AWS call. |
| `cost` | Cost Explorer month-to-date unblended cost, grouped by service, filtered on the tag `Environment=<env>`. |

A migrate task that exits non-zero does not update the service. The running tasks stay on the previous revision.

`scale` writes the desired count outside Terraform. The next `terraform apply` sets it back to 1 on lean (or to the full desired count, or to 0 when staging `parked=true`). `parked` does not stop RDS. Stopping the database is only `budgetops park`, which also pins lean autoscaling at 0. AWS starts a stopped RDS instance again after 7 days. `unpark` always registers min 1 / max 2. On a full stack, deregister that target or it fights the fixed count. The command is in `docs/saas/ARCHITECTURE.md`.

## Tests

Docker and git are injected. The suite uses moto and does not call AWS.

```bash
docker run --rm -v "$PWD:/src" -w /src python:3.12-slim sh -c "pip install -e .[test] && pytest -q"
```
