<#
.SYNOPSIS
    Copies the production database into the staging database (one direction only).

.DESCRIPTION
    Dumps budget-prod-db with pg_dump and restores it into budget-staging-db,
    replacing staging's data. Prod is only ever read; staging is the only target.
    Uses `docker cp` to move the dump as raw bytes so the SQL is never re-encoded
    by PowerShell.

    Both stacks must be running (make prod-up / make staging-up).

.EXAMPLE
    ./scripts/copy-prod-to-staging.ps1
    ./scripts/copy-prod-to-staging.ps1 -Force   # skip the confirmation prompt
#>
[CmdletBinding()]
param(
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$ProdDb    = 'budget-prod-db'
$StagingDb = 'budget-staging-db'
$DbUser    = 'budgetapp'
$DbName    = 'budgetapp'
$InPath    = '/tmp/prod-to-staging.sql'

function Assert-Running($name) {
    $running = docker ps --filter "name=^/$name$" --format '{{.Names}}'
    if ($running -ne $name) {
        throw "Container '$name' is not running. Start both stacks first (make prod-up / make staging-up)."
    }
}

Assert-Running $ProdDb
Assert-Running $StagingDb

Write-Host "This will OVERWRITE the staging database ($StagingDb) with a copy of production ($ProdDb)." -ForegroundColor Yellow
if (-not $Force) {
    $answer = Read-Host "Type 'staging' to confirm you are replacing STAGING (not prod)"
    if ($answer -ne 'staging') {
        Write-Host "Aborted." -ForegroundColor Red
        exit 1
    }
}

$hostTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("prod-to-staging-{0}.sql" -f ([guid]::NewGuid()))

try {
    Write-Host "Dumping $ProdDb ..." -ForegroundColor Cyan
    docker exec $ProdDb pg_dump -U $DbUser -d $DbName --clean --if-exists -f $InPath
    if ($LASTEXITCODE -ne 0) { throw "pg_dump failed." }

    Write-Host "Transferring dump ..." -ForegroundColor Cyan
    docker cp "${ProdDb}:${InPath}" $hostTmp
    if ($LASTEXITCODE -ne 0) { throw "docker cp from prod failed." }
    docker cp $hostTmp "${StagingDb}:${InPath}"
    if ($LASTEXITCODE -ne 0) { throw "docker cp to staging failed." }

    Write-Host "Restoring into $StagingDb ..." -ForegroundColor Cyan
    docker exec $StagingDb psql -U $DbUser -d $DbName -v ON_ERROR_STOP=1 -f $InPath
    if ($LASTEXITCODE -ne 0) { throw "psql restore failed." }

    Write-Host "Done. Staging now mirrors production." -ForegroundColor Green
}
finally {
    if (Test-Path $hostTmp) { Remove-Item $hostTmp -Force }
    docker exec $ProdDb    sh -c "rm -f $InPath" 2>$null
    docker exec $StagingDb sh -c "rm -f $InPath" 2>$null
}
