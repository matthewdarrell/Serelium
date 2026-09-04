<#
.SYNOPSIS
    Take a production Postgres dump into BACKUP_DIR immediately.

.DESCRIPTION
    Runs scripts/backup.sh in a one-shot container on the prod internal
    network (same image and mount as the daily sidecar). Prod is only read.
    Requires the production stack to be up (make prod-up).

.EXAMPLE
    ./scripts/backup-now.ps1
    make backup-now
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path $PSScriptRoot -Parent
$EnvFile  = Join-Path $RepoRoot '.env.prod'

function Read-DotEnv([string]$Path, [string]$Key, [string]$Default) {
    if (-not (Test-Path $Path)) { return $Default }
    foreach ($line in Get-Content $Path) {
        if ($line -match "^\s*$([regex]::Escape($Key))=(.*)$") {
            return $Matches[1].Trim().Trim('"').Trim("'")
        }
    }
    return $Default
}

function Assert-Running([string]$Name) {
    $running = docker ps --filter "name=^/${Name}$" --format '{{.Names}}'
    if ($running -ne $Name) {
        throw "Container '$Name' is not running. Start production first (make prod-up)."
    }
}

Assert-Running 'budget-prod-db'

$BackupDir = Read-DotEnv $EnvFile 'BACKUP_DIR' 'C:/Users/Matthew/Backups/budget'
New-Item -ItemType Directory -Force -Path $BackupDir | Out-Null

Write-Host "Dumping budget-prod-db into $BackupDir ..." -ForegroundColor Cyan

Push-Location $RepoRoot
try {
    docker compose -f docker-compose.backup.yml -p budget-backup --env-file .env.prod `
        run --rm --no-deps --name budget-backup-once --entrypoint /bin/sh backup `
        -c "tr -d '\r' < /backup.sh > /tmp/backup.sh && /bin/sh /tmp/backup.sh"
    if ($LASTEXITCODE -ne 0) { throw "backup dump failed." }
}
finally {
    Pop-Location
}

Write-Host "Done. Latest dumps:" -ForegroundColor Green
Get-ChildItem $BackupDir -Filter 'budget-prod-*.dump' |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 5 |
    ForEach-Object { Write-Host ("  {0}  {1:N0} bytes" -f $_.Name, $_.Length) }
