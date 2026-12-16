# End-to-end smoke test for the local SaaS stack (http://localhost:8095).
# Refuses any app or Mailpit URL that is not loopback HTTP.
# Does not print API keys, passwords, or the webhook secret.
param(
    [string]$AppUrl = "http://localhost:8095",
    [string]$MailpitUrl = "http://localhost:8026",
    [string]$WebhookUrl = "http://127.0.0.1:8095/api/stripe/webhook"
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Net.Http

function Test-LoopbackHttp([string]$Candidate) {
    if ([string]::IsNullOrWhiteSpace($Candidate)) { return $false }
    if ($Candidate -match '(?i)://[^/]*@') { return $false }
    if ($Candidate -match '(?i)://[^/]*localhost\.') { return $false }
    $parsed = $null
    if (-not [Uri]::TryCreate($Candidate, [UriKind]::Absolute, [ref]$parsed)) { return $false }
    if ($parsed.Scheme -ne "http") { return $false }
    if (-not [string]::IsNullOrEmpty($parsed.UserInfo)) { return $false }
    $hostName = $parsed.IdnHost
    if ([string]::IsNullOrWhiteSpace($hostName)) { $hostName = $parsed.Host }
    $hostName = $hostName.Trim().Trim([char[]]@('[', ']'))
    if ($hostName -eq "localhost") { return $true }
    $ip = $null
    if (-not [System.Net.IPAddress]::TryParse($hostName, [ref]$ip)) { return $false }
    return $ip.Equals([System.Net.IPAddress]::Loopback) -or $ip.Equals([System.Net.IPAddress]::IPv6Loopback)
}

function New-AppClient([string]$BaseUrl) {
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $true
    $client = New-Object System.Net.Http.HttpClient($handler)
    $client.BaseAddress = New-Object System.Uri($BaseUrl.TrimEnd('/') + "/")
    $client.Timeout = [TimeSpan]::FromSeconds(60)
    return $client
}

function Send-Request($Client, [string]$Method, [string]$Path, $Content, [string]$ApiKey) {
    $request = New-Object System.Net.Http.HttpRequestMessage(([System.Net.Http.HttpMethod]$Method), $Path)
    if (-not [string]::IsNullOrEmpty($ApiKey)) {
        [void]$request.Headers.TryAddWithoutValidation("X-Api-Key", $ApiKey)
    }
    if ($null -ne $Content) { $request.Content = $Content }
    $response = $Client.SendAsync($request).GetAwaiter().GetResult()
    $body = ""
    if ($null -ne $response.Content) {
        $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    }
    return @{ Status = [int]$response.StatusCode; Body = $body }
}

function Get-FormToken([string]$Html) {
    $match = [regex]::Match($Html, 'name="__RequestVerificationToken"[^>]*value="([^"]+)"')
    if (-not $match.Success) {
        $match = [regex]::Match($Html, 'value="([^"]+)"[^>]*name="__RequestVerificationToken"')
    }
    if (-not $match.Success) { throw "Antiforgery token was missing." }
    return $match.Groups[1].Value
}

function New-Form([hashtable]$Fields) {
    $pairs = New-Object 'System.Collections.Generic.List[System.Collections.Generic.KeyValuePair[string,string]]'
    foreach ($key in $Fields.Keys) {
        $pairs.Add((New-Object 'System.Collections.Generic.KeyValuePair[string,string]'($key, [string]$Fields[$key])))
    }
    # New-Object unrolls the list into one argument per field.
    return [System.Net.Http.FormUrlEncodedContent]::new($pairs)
}

function Assert-Status($Result, [int]$Expected, [string]$Step) {
    if ($Result.Status -ne $Expected) {
        $detail = $Result.Body
        if ($detail.Length -gt 400) { $detail = $detail.Substring(0, 400) }
        throw "$Step returned $($Result.Status), expected $Expected. $detail"
    }
}

if (-not (Test-LoopbackHttp $AppUrl)) { Write-Output "Refused: app URL must be http on localhost, 127.0.0.1, or ::1."; exit 2 }
if (-not (Test-LoopbackHttp $MailpitUrl)) { Write-Output "Refused: Mailpit URL must be http on localhost, 127.0.0.1, or ::1."; exit 2 }
if (-not (Test-LoopbackHttp $WebhookUrl)) { Write-Output "Refused: webhook URL must be http on localhost, 127.0.0.1, or ::1."; exit 2 }

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$webhookScript = Join-Path $repo "scripts\saas\send-test-webhook.ps1"
$password = "Smoke-pass-1"
$stamp = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
$emailA = "smoke-a-$stamp@example.com"
$emailB = "smoke-b-$stamp@example.com"

$deadline = [DateTime]::UtcNow.AddMinutes(2)
do {
    try {
        $health = Invoke-WebRequest -Uri ($AppUrl.TrimEnd('/') + "/healthz") -UseBasicParsing -TimeoutSec 5
        if ([int]$health.StatusCode -eq 200) { break }
    }
    catch { }
    if ([DateTime]::UtcNow -gt $deadline) { throw "Timed out waiting for $AppUrl/healthz." }
    Start-Sleep -Seconds 2
} while ($true)
Write-Output "healthz 200"

function Register-Tenant($Client, [string]$Email) {
    $signupPage = Send-Request $Client "GET" "signup" $null ""
    Assert-Status $signupPage 200 "GET /signup"
    $signup = Send-Request $Client "POST" "signup" (New-Form @{
        Email = $Email
        Password = $password
        __RequestVerificationToken = (Get-FormToken $signupPage.Body)
    }) ""
    Assert-Status $signup 200 "POST /signup"
    if ($signup.Body -notlike "*Check your email to verify your account.*") {
        throw "Signup did not ask $Email to verify."
    }

    $link = $null
    $mailDeadline = [DateTime]::UtcNow.AddSeconds(40)
    do {
        $list = Invoke-RestMethod -Uri ($MailpitUrl.TrimEnd('/') + "/api/v1/messages") -TimeoutSec 10
        foreach ($message in @($list.messages)) {
            $to = @($message.To | ForEach-Object { $_.Address }) -join ","
            if ($to -notlike "*$Email*") { continue }
            $full = Invoke-RestMethod -Uri ($MailpitUrl.TrimEnd('/') + "/api/v1/message/$($message.ID)") -TimeoutSec 10
            $text = [string]$full.Text
            $match = [regex]::Match($text, 'https?://[^\s]+/verify-email\?[^\s]+')
            if ($match.Success) { $link = $match.Groups[0].Value.TrimEnd('.') ; break }
        }
        if ($link) { break }
        if ([DateTime]::UtcNow -gt $mailDeadline) { throw "Mailpit had no verification link for $Email." }
        Start-Sleep -Seconds 1
    } while ($true)

    $verify = Send-Request $Client "GET" $link $null ""
    Assert-Status $verify 200 "GET verification link"
    if ($verify.Body -notlike "*Your email is verified*") { throw "Verification page did not confirm $Email." }

    $loginPage = Send-Request $Client "GET" "login" $null ""
    Assert-Status $loginPage 200 "GET /login"
    $login = Send-Request $Client "POST" "login" (New-Form @{
        UserName = $Email
        Password = $password
        RememberMe = "true"
        __RequestVerificationToken = (Get-FormToken $loginPage.Body)
    }) ""
    Assert-Status $login 302 "POST /login"

    $json = '{"name":"smoke"}'
    $content = New-Object System.Net.Http.StringContent($json, [Text.Encoding]::UTF8, "application/json")
    $created = Send-Request $Client "POST" "api/local-smoke/api-key" $content ""
    Assert-Status $created 200 "POST /api/local-smoke/api-key"
    $parsed = $created.Body | ConvertFrom-Json
    if ([string]::IsNullOrWhiteSpace($parsed.apiKey) -or $parsed.workspaceId -lt 1) {
        throw "Smoke key response was missing a key or workspace."
    }
    if ($parsed.apiKey -notlike "bgt_*") { throw "Smoke key did not use the bgt_ prefix." }
    return @{ ApiKey = [string]$parsed.apiKey; WorkspaceId = [int]$parsed.workspaceId; Prefix = [string]$parsed.prefix }
}

$clientA = New-AppClient $AppUrl
$api = New-AppClient $AppUrl
try {
    $tenantA = Register-Tenant $clientA $emailA
    Write-Output ("tenant A signed in, key prefix {0}, workspace {1}" -f $tenantA.Prefix, $tenantA.WorkspaceId)

    $me = Send-Request $api "GET" "api/v1/me" $null $tenantA.ApiKey
    Assert-Status $me 200 "GET /api/v1/me"
    $meJson = $me.Body | ConvertFrom-Json
    if ([int]$meJson.workspaceId -ne $tenantA.WorkspaceId) { throw "API key workspace did not match the smoke key." }
    Write-Output ("GET /api/v1/me workspace {0} status {1}" -f $meJson.workspaceId, $meJson.subscriptionStatus)

    function Send-Webhook([string]$Type, [string]$EventId, [string]$Status) {
        $output = & powershell.exe -NoProfile -File $webhookScript `
            -Url $WebhookUrl `
            -EventType $Type `
            -EventId $EventId `
            -CustomerId "cus_smoke_$stamp" `
            -SubscriptionId "sub_smoke_$stamp" `
            -WorkspaceId ([string]$tenantA.WorkspaceId) `
            -Status $Status
        if ($LASTEXITCODE -ne 0) { throw "Webhook $Type failed ($LASTEXITCODE): $output" }
        Write-Output ("webhook {0} {1}" -f $Type, ($output | Select-Object -Last 1))
    }

    Send-Webhook "checkout.session.completed" "evt_smoke_checkout_$stamp" "active"
    Send-Webhook "customer.subscription.updated" "evt_smoke_active_$stamp" "active"

    $billing = Send-Request $api "GET" "api/v1/billing" $null $tenantA.ApiKey
    Assert-Status $billing 200 "GET /api/v1/billing"
    $billingJson = $billing.Body | ConvertFrom-Json
    if ($billingJson.status -ne "active") { throw "Billing status was $($billingJson.status), expected active." }
    Write-Output ("billing status {0} plan {1}" -f $billingJson.status, $billingJson.plan)

    $categoryJson = '{"name":"Smoke Rent","type":"Flexible"}'
    $categoryBody = New-Object System.Net.Http.StringContent($categoryJson, [Text.Encoding]::UTF8, "application/json")
    $category = Send-Request $api "POST" "api/v1/categories" $categoryBody $tenantA.ApiKey
    Assert-Status $category 201 "POST /api/v1/categories"
    $categoryId = [int](($category.Body | ConvertFrom-Json).id)
    Write-Output ("created category {0}" -f $categoryId)

    $clientB = New-AppClient $AppUrl
    try {
        $tenantB = Register-Tenant $clientB $emailB
        Write-Output ("tenant B signed in, key prefix {0}, workspace {1}" -f $tenantB.Prefix, $tenantB.WorkspaceId)
        if ($tenantB.WorkspaceId -eq $tenantA.WorkspaceId) { throw "Both tenants landed in the same workspace." }

        $stolen = Send-Request $api "GET" "api/v1/categories/$categoryId" $null $tenantB.ApiKey
        if ($stolen.Status -ne 404) { throw "Tenant B read tenant A's category (HTTP $($stolen.Status))." }
        $list = Send-Request $api "GET" "api/v1/categories" $null $tenantB.ApiKey
        Assert-Status $list 200 "GET /api/v1/categories as tenant B"
        if ($list.Body -like "*Smoke Rent*") { throw "Tenant B's category list included tenant A's category." }
        Write-Output "tenant B cannot read tenant A's category (404)"
    }
    finally {
        $clientB.Dispose()
    }
}
finally {
    $clientA.Dispose()
    $api.Dispose()
}

Write-Output "smoke passed"
exit 0
