# Static checks for infra/ and ops/budgetops, plus an optional LocalStack bootstrap.
# LocalStack failure is printed and does not fail this script.
# Dummy AWS credentials are passed only into the LocalStack containers.

$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $PSScriptRoot
$Infra = Join-Path $Root "infra"
$Ops = Join-Path $Root "ops\budgetops"

function Invoke-Docker {
    param([Parameter(Mandatory = $true)][string[]]$DockerArgs)
    Write-Host (">> docker " + ($DockerArgs -join " "))
    & docker @DockerArgs
    if ($LASTEXITCODE -ne 0) {
        throw "docker exited $LASTEXITCODE"
    }
}

function Invoke-TerraformValidate {
    param([Parameter(Mandatory = $true)][string]$Workdir)
    Invoke-Docker @(
        "run", "--rm",
        "-v", "${Infra}:/infra",
        "-w", $Workdir,
        "--entrypoint", "sh",
        "hashicorp/terraform:1.9",
        "-c", "terraform init -backend=false -input=false && terraform validate"
    )
}

Write-Host "== terraform fmt =="
Invoke-Docker @(
    "run", "--rm",
    "-v", "${Infra}:/infra",
    "-w", "/infra",
    "hashicorp/terraform:1.9",
    "fmt", "-check", "-recursive"
)

Write-Host "== terraform validate =="
# Terraform 1.9 validate does not accept -var. The default cost_profile is lean.
# Both branches are in the configuration validate parses. Selecting full is the
# commented cost_profile = "full" line in each terraform.tfvars.example.
Invoke-TerraformValidate "/infra/bootstrap"
Invoke-TerraformValidate "/infra/envs/staging"
Invoke-TerraformValidate "/infra/envs/prod"
foreach ($example in @(
        (Join-Path $Infra "envs\staging\terraform.tfvars.example"),
        (Join-Path $Infra "envs\prod\terraform.tfvars.example")
    )) {
    if (-not (Select-String -Path $example -Pattern 'cost_profile\s*=\s*"full"' -Quiet)) {
        throw "missing commented cost_profile = `"full`" in $example"
    }
}
Write-Host "full profile example is present in both terraform.tfvars.example files"

Write-Host "== tflint =="
& docker run --rm -v "${Infra}:/infra" -w /infra --entrypoint sh ghcr.io/terraform-linters/tflint:latest -c "tflint --init"
if ($LASTEXITCODE -ne 0) {
    Write-Host "tflint --init could not install the AWS ruleset. Running default rules."
    $emptyConfig = Join-Path $env:TEMP "budget-saas-tflint-empty.hcl"
    Set-Content -Path $emptyConfig -Value "" -Encoding ascii
    Invoke-Docker @(
        "run", "--rm",
        "-v", "${Infra}:/infra",
        "-v", "${emptyConfig}:/empty.hcl:ro",
        "-w", "/infra",
        "--entrypoint", "sh",
        "ghcr.io/terraform-linters/tflint:latest",
        "-c", "tflint --recursive --config /empty.hcl"
    )
}
else {
    Invoke-Docker @(
        "run", "--rm",
        "-v", "${Infra}:/infra",
        "-w", "/infra",
        "--entrypoint", "sh",
        "ghcr.io/terraform-linters/tflint:latest",
        "-c", "tflint --recursive"
    )
}

Write-Host "== checkov =="
Invoke-Docker @(
    "run", "--rm",
    "-v", "${Infra}:/tf",
    "-w", "/tf",
    "bridgecrew/checkov:latest",
    "-d", "/tf",
    "--framework", "terraform",
    "--compact",
    "--quiet"
)

Write-Host "== budgetops pytest =="
Invoke-Docker @(
    "run", "--rm",
    "-v", "${Ops}:/src",
    "-w", "/src",
    "python:3.12-slim",
    "sh", "-c", "pip install -q -e .[test] && pytest -q"
)

function Remove-LocalStackState {
    $names = @(
        "terraform.tfstate",
        "terraform.tfstate.backup",
        "crash.log",
        "localstack.auto.tfvars"
    )
    foreach ($name in $names) {
        $path = Join-Path $Infra "bootstrap\$name"
        if (Test-Path $path) {
            Remove-Item -Force $path
        }
    }
}

function Invoke-DockerIgnore {
    # Docker writes "not found" to stderr. With ErrorAction Stop that aborts the script.
    # Assigning the output keeps $LASTEXITCODE. A pipe to Out-Null does not.
    param([Parameter(Mandatory = $true)][string[]]$DockerArgs)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    $null = & docker @DockerArgs 2>&1
    $code = $LASTEXITCODE
    $ErrorActionPreference = $previous
    return $code
}

function Invoke-LocalStackBootstrap {
    # Native stderr must not become a terminating error. Exit codes are checked below.
    $ErrorActionPreference = "Continue"
    $container = "budget-saas-localstack"
    $network = "budget-saas-localstack-net"
    $volume = "budget-saas-localstack-data"
    try {
        Invoke-DockerIgnore @("rm", "-f", $container) | Out-Null
        Invoke-DockerIgnore @("network", "rm", $network) | Out-Null
        $networkCreated = Invoke-DockerIgnore @("network", "create", $network)
        if ($networkCreated -ne 0) {
            Write-Host "LOCALSTACK: skipped. Could not create network $network."
            return
        }
        $volumeCreated = Invoke-DockerIgnore @("volume", "create", $volume)
        if ($volumeCreated -ne 0) {
            Write-Host "LOCALSTACK: skipped. Could not create volume $volume."
            return
        }

        # localstack/localstack:latest (2026.03+) exits unless LOCALSTACK_AUTH_TOKEN is set.
        # 4.14.0 is the last Community image that starts with no account and no token.
        # SERVICES is limited to what bootstrap and the secret probe use.
        & docker run -d --name $container --network $network -p 4566:4566 `
            -e SERVICES=s3,s3control,dynamodb,secretsmanager,sts,iam `
            -v "${volume}:/var/lib/localstack" `
            localstack/localstack:4.14.0
        if ($LASTEXITCODE -ne 0) {
            Write-Host "LOCALSTACK: skipped. Could not start $container. Port 4566 may be in use, or the image is missing."
            return
        }

        $ready = $false
        for ($i = 0; $i -lt 40; $i++) {
            try {
                $resp = Invoke-WebRequest -Uri "http://127.0.0.1:4566/_localstack/health" -UseBasicParsing -TimeoutSec 3
                if ($resp.StatusCode -eq 200) {
                    $ready = $true
                    break
                }
            }
            catch {
                # Not up yet.
            }
            Start-Sleep -Seconds 3
        }
        if (-not $ready) {
            Write-Host "LOCALSTACK: skipped. $container did not become healthy on port 4566."
            return
        }

        # Provider 6 calls S3 Control at <account>.<localstack-host>. That name is not in DNS.
        $localstackIp = (& docker inspect -f "{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}" $container)
        $localstackIp = "$localstackIp".Trim()
        if (-not $localstackIp) {
            Write-Host "LOCALSTACK: skipped. Could not read the container IP."
            return
        }

        Write-Host "== localstack bootstrap apply =="
        & docker run --rm --network $network `
            --add-host "000000000000.${container}:${localstackIp}" `
            -v "${Infra}:/infra" -w /infra/bootstrap `
            -e AWS_ACCESS_KEY_ID=test `
            -e AWS_SECRET_ACCESS_KEY=test `
            -e AWS_DEFAULT_REGION=us-east-1 `
            -e AWS_EC2_METADATA_DISABLED=true `
            -e AWS_ENDPOINT_URL=http://${container}:4566 `
            --entrypoint sh hashicorp/terraform:1.9 `
            -c "terraform init -backend=false -input=false && terraform apply -auto-approve -input=false -var state_bucket_name=budget-saas-tfstate-local -var s3_use_path_style=true"
        if ($LASTEXITCODE -ne 0) {
            Write-Host "LOCALSTACK: skipped. Bootstrap apply failed. Real AWS resources were not changed to satisfy LocalStack."
            return
        }

        $probe = "localstack-probe-value"
        $null = & docker exec $container awslocal secretsmanager create-secret --name budget-staging/localstack-probe --secret-string $probe 2>&1
        if ($LASTEXITCODE -ne 0) {
            Write-Host "LOCALSTACK: bootstrap apply succeeded. Secret round trip failed on create."
            return
        }
        $stored = & docker exec $container awslocal secretsmanager get-secret-value --secret-id budget-staging/localstack-probe --query SecretString --output text 2>&1
        if ($LASTEXITCODE -ne 0 -or "$stored".Trim() -ne $probe) {
            Write-Host "LOCALSTACK: bootstrap apply succeeded. Secret round trip did not match (value not printed)."
            return
        }
        Write-Host "LOCALSTACK: bootstrap apply succeeded and the secret round trip matched."
    }
    finally {
        Invoke-DockerIgnore @("rm", "-f", $container) | Out-Null
        Invoke-DockerIgnore @("network", "rm", $network) | Out-Null
        Invoke-DockerIgnore @("volume", "rm", $volume) | Out-Null
        Remove-LocalStackState
    }
}

Write-Host "== localstack (optional) =="
try {
    Invoke-LocalStackBootstrap
}
catch {
    Write-Host "LOCALSTACK: skipped. $($_.Exception.Message)"
}

Write-Host "check-infra: static checks passed."
