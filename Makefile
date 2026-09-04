.PHONY: net-create up-all down-all \
        prod-up prod-down prod-restart prod-logs prod-build \
        staging-up staging-down staging-restart staging-logs staging-build \
        proxy-up proxy-down proxy-logs \
        backup-up backup-down backup-now backup-logs backup-restore \
        copy-prod-to-staging \
        build run stop restart logs logs-app logs-db clean \
        test test-verbose test-filter coverage \
        staging-psql prod-psql migrate-add build-solution clean-solution help

# Compose invocations for each isolated stack. Same docker-compose.yml, different
# project name (-p) + env file, so prod and staging coexist with separate
# containers, volumes, and ports.
PROD    = docker compose -p budget-prod --env-file .env.prod
STAGING = docker compose -p budget-staging --env-file .env.staging
PROXY   = docker compose -f docker-compose.proxy.yml -p budget-proxy
BACKUP  = docker compose -f docker-compose.backup.yml -p budget-backup --env-file .env.prod

# ── Shared network + all stacks ───────────────────────────────

net-create:
	-docker network create budget_proxy

up-all: net-create prod-up staging-up proxy-up backup-up
	@echo "prod:    http://budget.local  (or http://localhost:8090)"
	@echo "staging: http://staging.budget.local  (or http://localhost:8091)"
	@echo "backups: daily pg_dump of prod (make backup-now / backup-restore)"

down-all: backup-down proxy-down staging-down prod-down

# ── Production stack ──────────────────────────────────────────

prod-up: net-create
	$(PROD) up -d --build
	$(MAKE) backup-up

prod-build:
	$(PROD) build

prod-down: backup-down
	$(PROD) down

prod-restart: backup-down
	$(PROD) down
	$(PROD) up -d --build
	$(MAKE) backup-up

prod-logs:
	$(PROD) logs -f

# ── Staging stack ─────────────────────────────────────────────

staging-up: net-create
	$(STAGING) up -d --build

staging-build:
	$(STAGING) build

staging-down:
	$(STAGING) down

staging-restart:
	$(STAGING) down
	$(STAGING) up -d --build

staging-logs:
	$(STAGING) logs -f

# ── Caddy reverse proxy ───────────────────────────────────────

proxy-up: net-create
	$(PROXY) up -d

proxy-down:
	$(PROXY) down

proxy-logs:
	$(PROXY) logs -f

# ── Production backups (pg_dump onto a host folder) ───────────
# Sidecar joins budget-prod_internal, so prod must be up first.
# Dumps go to BACKUP_DIR (see .env.prod), not the Postgres volume.

backup-up:
	$(BACKUP) up -d

backup-down:
	-$(BACKUP) down

backup-now:
	powershell -NoProfile -File scripts/backup-now.ps1

backup-logs:
	$(BACKUP) logs -f

# FILE is required. TARGET=staging (default) or TARGET=prod (must type 'prod').
backup-restore:
	@test -n "$(FILE)" || (echo "Usage: make backup-restore FILE=budget-prod-YYYYMMDD-HHMMSS.dump [TARGET=staging]" && exit 1)
	powershell -NoProfile -File scripts/restore-backup.ps1 -File "$(FILE)" -Target "$(or $(TARGET),staging)"

# ── Copy prod data into staging ───────────────────────────────

copy-prod-to-staging:
	powershell -NoProfile -File scripts/copy-prod-to-staging.ps1

# ── Legacy single-stack aliases (point at production) ─────────

build: prod-build
run: prod-up
stop: prod-down
restart: prod-restart
logs: prod-logs
logs-app: prod-logs
logs-db:
	$(PROD) logs -f db
clean:
	-$(BACKUP) down
	$(PROD) down -v --rmi local
	$(STAGING) down -v --rmi local

# ── Testing ───────────────────────────────────────────────────
# The xUnit suite runs in-process against the EF InMemory provider — no Docker,
# no database, no network. Exercising the real app is done on the staging stack
# (make staging-up), which is the only place the app actually runs.

test:
	dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj

test-verbose:
	dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj --verbosity normal

test-filter:
	@test -n "$(FILTER)" || (echo "Usage: make test-filter FILTER=BudgetPlanServiceTests" && exit 1)
	dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj --filter "FullyQualifiedName~$(FILTER)"

coverage:
	dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj --collect:"XPlat Code Coverage"

# ── Database ──────────────────────────────────────────────────
# There is no `migrate` target: each app container applies pending migrations on
# startup via Database.Migrate(), so `make staging-restart` IS the migrate step.

staging-psql:
	docker exec -it budget-staging-db psql -U budgetapp -d budgetapp

prod-psql:
	docker exec -it budget-prod-db psql -U budgetapp -d budgetapp

migrate-add:
	@test -n "$(NAME)" || (echo "Usage: make migrate-add NAME=YourMigrationName" && exit 1)
	dotnet ef migrations add $(NAME) --project BudgetApp.Infrastructure --startup-project BudgetApp.Web

# ── .NET solution ─────────────────────────────────────────────

build-solution:
	dotnet build BudgetApp.sln

clean-solution:
	dotnet clean BudgetApp.sln

# ── Help ──────────────────────────────────────────────────────

help:
	@echo ""
	@echo "First-time setup:"
	@echo "  1. cp .env.example .env.prod  &  .env.staging  (fill in secrets)"
	@echo "  2. make up-all"
	@echo "  3. Add LAN name resolution for budget.local / staging.budget.local (see CLAUDE.md)"
	@echo ""
	@echo "All stacks:"
	@echo "  make up-all                          net + prod + staging + proxy + backup sidecar"
	@echo "  make down-all                        Stop everything"
	@echo "  make net-create                      Create shared budget_proxy network"
	@echo ""
	@echo "Production  (http://budget.local | http://localhost:8090):"
	@echo "  make prod-up / prod-down / prod-restart / prod-logs"
	@echo ""
	@echo "Staging     (http://staging.budget.local | http://localhost:8091):"
	@echo "  make staging-up / staging-down / staging-restart / staging-logs"
	@echo ""
	@echo "Proxy (Caddy):"
	@echo "  make proxy-up / proxy-down / proxy-logs"
	@echo ""
	@echo "Backups (prod pg_dump -> BACKUP_DIR, 14-day retention, 03:00 daily):"
	@echo "  make backup-up / backup-down / backup-logs"
	@echo "  make backup-now                      Dump prod right now"
	@echo "  make backup-restore FILE=foo.dump    Restore into STAGING (type 'staging')"
	@echo "  make backup-restore FILE=foo.dump TARGET=prod"
	@echo "                                        Restore into PRODUCTION (type 'prod')"
	@echo ""
	@echo "Data:"
	@echo "  make copy-prod-to-staging            Overwrite staging DB with prod's data"
	@echo ""
	@echo "Testing (xUnit runs in-process on EF InMemory - no Docker needed):"
	@echo "  make test                            Run all tests"
	@echo "  make test-verbose                    Run all tests with detailed output"
	@echo "  make test-filter FILTER=ClassName    Run tests matching class or method name"
	@echo "  make coverage                        Run tests with code coverage collection"
	@echo ""
	@echo "  To exercise the real app, deploy to staging: make staging-restart"
	@echo ""
	@echo "Database (PostgreSQL only - migrations auto-apply on container start):"
	@echo "  make migrate-add NAME=MyMigration    Create new EF migration"
	@echo "  make staging-psql                    Open a psql shell on staging"
	@echo "  make prod-psql                       Open a psql shell on production"
	@echo ""
	@echo "Solution:"
	@echo "  make build-solution                  Build entire .NET solution"
	@echo "  make clean-solution                  Clean build artifacts"
	@echo ""
