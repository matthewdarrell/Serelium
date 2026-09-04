<#
.SYNOPSIS
    Restore a pg_dump custom-format file into staging (default) or production.

.DESCRIPTION
    Stops the target web container, restores with pg_restore --clean, then
    starts web again so it re-applies any newer migrations on boot.

    Staging is the default target. Restoring production requires typing 'prod'.
    Prod dumps are never written by this script.

.EXAMPLE
    ./scripts/restore-backup.ps1 -File budget-prod-20260903-030000.dump
    ./scripts/restore-backup.ps1 -File C:\Users\Matthew\Backups\budget\budget-prod-20260903-030000.dump -Target staging
    make backup-restore FILE=budget-prod-20260903-030000.dump
    make backup-restore FILE=budget-prod-20260903-030000.dump TARGET=prod
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$File,

    [ValidateSet('staging', 'prod')]
    [string]$Target = 'staging',

    [switch]$Force
)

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
        throw "Container '$Name' is not running."
    }
}

$BackupDir = Read-DotEnv $EnvFile 'BACKUP_DIR' 'C:/Users/Matthew/Backups/budget'

if (-not (Test-Path -LiteralPath $File)) {
    $candidate = Join-Path $BackupDir $File
    if (Test-Path -LiteralPath $candidate) {
        $File = $candidate
    } else {
        throw "Dump file not found: $File (also looked in $BackupDir)"
    }
}

$File = (Resolve-Path -LiteralPath $File).Path
if ($File -notmatch '\.dump$') {
    throw "Expected a pg_dump custom-format file (*.dump), got: $File"
}

$db  = "budget-$Target-db"
$web = "budget-$Target-web"

Assert-Running $db
Assert-Running $web

Write-Host "This will OVERWRITE the $Target database ($db) from:" -ForegroundColor Yellow
Write-Host "  $File"
if (-not $Force) {
    $answer = Read-Host "Type '$Target' to confirm"
    if ($answer -ne $Target) {
        Write-Host "Aborted." -ForegroundColor Red
        exit 1
    }
}

$remote = '/tmp/restore.dump'

Write-Host "Stopping $web ..." -ForegroundColor Cyan
docker stop $web | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Failed to stop $web." }

try {
    Write-Host "Copying dump into $db ..." -ForegroundColor Cyan
    docker cp $File "${db}:${remote}"
    if ($LASTEXITCODE -ne 0) { throw "docker cp failed." }

    Write-Host "Terminating leftover sessions on $db ..." -ForegroundColor Cyan
    docker exec $db psql -U budgetapp -d postgres -v ON_ERROR_STOP=1 -c `
        "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = 'budgetapp' AND pid <> pg_backend_pid();" | Out-Null

    Write-Host "Restoring into $db ..." -ForegroundColor Cyan
    docker exec $db pg_restore -U budgetapp -d budgetapp --clean --if-exists --no-owner --exit-on-error $remote
    if ($LASTEXITCODE -ne 0) { throw "pg_restore failed." }

    Write-Host "Restore complete." -ForegroundColor Green
}
finally {
    docker exec $db sh -c "rm -f $remote" 2>$null
    Write-Host "Starting $web ..." -ForegroundColor Cyan
    docker start $web | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Write-Host "WARNING: failed to start $web — start it manually." -ForegroundColor Red
    }
}
