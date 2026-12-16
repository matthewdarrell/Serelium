# Local checks. Infra checks run only after scripts/check-infra.ps1 exists.
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$dotnet = "C:\Program Files\dotnet\dotnet.exe"
& $dotnet test (Join-Path $root "BudgetApp.sln") --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$infra = Join-Path $PSScriptRoot "check-infra.ps1"
if (Test-Path $infra) {
    & $infra
    exit $LASTEXITCODE
}

exit 0
