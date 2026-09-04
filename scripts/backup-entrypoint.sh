#!/bin/sh
# Long-running sidecar: cron a daily dump at 03:00 in $TZ.
# Bind-mounted scripts are :ro (and may have CRLF from Windows); copy to /tmp.
set -eu

tr -d '\r' < /backup.sh > /tmp/backup.sh

if [ -n "${TZ:-}" ] && [ ! -e "/usr/share/zoneinfo/${TZ}" ]; then
    apk add --no-cache tzdata >/dev/null
fi

mkdir -p /backups

# BusyBox crond reads /etc/crontabs/root (not crontab -).
printf '%s\n' "0 3 * * * /bin/sh /tmp/backup.sh >> /backups/backup.log 2>&1" > /etc/crontabs/root

echo "[$(date +%Y-%m-%dT%H:%M:%S)] backup sidecar started; daily dump at 03:00 ${TZ:-UTC} (keep ${BACKUP_KEEP_DAYS:-14} days)"
exec crond -f -l 8
