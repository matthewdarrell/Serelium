#!/bin/sh
# Dump production Postgres into /backups and prune files older than BACKUP_KEEP_DAYS.
# Runs inside the backup sidecar (or a one-shot `compose run`). Do not run on the host.
set -eu

BACKUPS="${BACKUP_DIR_CONTAINER:-/backups}"
KEEP_DAYS="${BACKUP_KEEP_DAYS:-14}"
HOST="${PGHOST:-budget-prod-db}"
DBUSER="${PGUSER:-budgetapp}"
DB="${PGDATABASE:-budgetapp}"

mkdir -p "$BACKUPS"

STAMP=$(date +%Y%m%d-%H%M%S)
FILE="${BACKUPS}/budget-prod-${STAMP}.dump"

now() { date +%Y-%m-%dT%H:%M:%S; }

echo "[$(now)] dumping ${DBUSER}@${HOST}/${DB} -> ${FILE}"

pg_dump -h "$HOST" -U "$DBUSER" -d "$DB" -Fc --no-owner -f "$FILE"

SIZE=$(wc -c < "$FILE" | tr -d ' ')
if [ "$SIZE" -lt 1024 ]; then
    echo "[$(now)] dump too small (${SIZE} bytes); deleting" >&2
    rm -f "$FILE"
    exit 1
fi

# Confirm the custom-format file is readable before we keep it.
pg_restore -l "$FILE" >/dev/null

echo "[$(now)] dump ok, ${SIZE} bytes"

# mtime-based retention so both daily cron files and manual backup-now files age out.
find "$BACKUPS" -maxdepth 1 -type f -name 'budget-prod-*.dump' -mtime +"${KEEP_DAYS}" | while read -r old; do
    echo "[$(now)] pruning $old"
    rm -f "$old"
done

echo "$(now) ${FILE} ${SIZE}" > "${BACKUPS}/.last-success"
echo "[$(now)] done"
