# Signs a Stripe webhook with the fake local secret and POSTs it.
# Refuses any URL whose host is not localhost, 127.0.0.1, or ::1.
# The secret is never printed. Do not point this at a real Stripe account.
param(
    [string]$Url = "http://127.0.0.1:8095/api/stripe/webhook",
    [string]$Secret = "whsec_test_fake_budget_saas",
    [string]$EventType = "checkout.session.completed",
    [string]$EventId = "",
    [string]$CustomerId = "cus_test_fake",
    [string]$SubscriptionId = "sub_test_fake",
    [string]$WorkspaceId = "1",
    [string]$Status = "active",
    [long]$Created = 0,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"

function Test-LocalWebhookUrl([string]$Candidate) {
    if ([string]::IsNullOrWhiteSpace($Candidate)) { return $false }
    if ($Candidate -match '(?i)://[^/]*@') { return $false }
    if ($Candidate -match '(?i)://[^/]*localhost\.') { return $false }

    $parsed = $null
    if (-not [Uri]::TryCreate($Candidate, [UriKind]::Absolute, [ref]$parsed)) { return $false }
    if ($parsed.Scheme -ne "http" -and $parsed.Scheme -ne "https") { return $false }
    if (-not [string]::IsNullOrEmpty($parsed.UserInfo)) { return $false }

    # Windows PowerShell 5.1 expands [::1] to 0000:0000:0000:0000:0000:0000:0000:0001.
    # Compare the two loopback addresses by value, and the name "localhost" as text.
    $hostName = $parsed.IdnHost
    if ([string]::IsNullOrWhiteSpace($hostName)) { $hostName = $parsed.Host }
    $hostName = $hostName.Trim().Trim([char[]]@('[', ']'))
    if ($hostName -eq "localhost") { return $true }

    $ip = $null
    if (-not [System.Net.IPAddress]::TryParse($hostName, [ref]$ip)) { return $false }
    return $ip.Equals([System.Net.IPAddress]::Loopback) -or $ip.Equals([System.Net.IPAddress]::IPv6Loopback)
}

if (-not (Test-LocalWebhookUrl $Url)) {
    Write-Output "Refused: webhook URL must be http or https on localhost, 127.0.0.1, or ::1."
    exit 2
}

if ([string]::IsNullOrWhiteSpace($EventId)) {
    $EventId = "evt_test_" + [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
}
if ($Created -le 0) {
    $Created = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
}

$periodEnd = $Created + 2592000
$customerJson = $CustomerId.Replace('\', '\\').Replace('"', '\"')
$subscriptionJson = $SubscriptionId.Replace('\', '\\').Replace('"', '\"')
$workspaceJson = $WorkspaceId.Replace('\', '\\').Replace('"', '\"')
$statusJson = $Status.Replace('\', '\\').Replace('"', '\"')
$typeJson = $EventType.Replace('\', '\\').Replace('"', '\"')
$idJson = $EventId.Replace('\', '\\').Replace('"', '\"')

switch ($EventType) {
    "invoice.payment_failed" {
        $object = @"
{`"id`":`"in_test_fake`",`"object`":`"invoice`",`"customer`":`"$customerJson`",`"parent`":{`"type`":`"subscription_details`",`"subscription_details`":{`"subscription`":`"$subscriptionJson`"}}}
"@.Trim()
    }
    "invoice.paid" {
        $object = @"
{`"id`":`"in_test_fake`",`"object`":`"invoice`",`"customer`":`"$customerJson`",`"parent`":{`"type`":`"subscription_details`",`"subscription_details`":{`"subscription`":`"$subscriptionJson`"}}}
"@.Trim()
    }
    "customer.subscription.created" { $subscription = $true }
    "customer.subscription.updated" { $subscription = $true }
    "customer.subscription.deleted" { $subscription = $true }
    default { $subscription = $false }
}

if ($EventType -like "customer.subscription.*") {
    $object = @"
{`"id`":`"$subscriptionJson`",`"object`":`"subscription`",`"customer`":`"$customerJson`",`"status`":`"$statusJson`",`"cancel_at_period_end`":false,`"metadata`":{`"workspace_id`":`"$workspaceJson`"},`"items`":{`"object`":`"list`",`"data`":[{`"id`":`"si_test_fake`",`"object`":`"subscription_item`",`"current_period_end`":$periodEnd,`"price`":{`"id`":`"price_fake_budget_saas`",`"object`":`"price`"}}]}}
"@.Trim()
}
elseif ($EventType -eq "checkout.session.completed") {
    $object = @"
{`"id`":`"cs_test_fake`",`"object`":`"checkout.session`",`"mode`":`"subscription`",`"customer`":`"$customerJson`",`"subscription`":`"$subscriptionJson`",`"client_reference_id`":`"$workspaceJson`",`"metadata`":{`"workspace_id`":`"$workspaceJson`"}}
"@.Trim()
}
elseif (-not ($EventType -eq "invoice.paid" -or $EventType -eq "invoice.payment_failed")) {
    $object = @"
{`"id`":`"obj_test_fake`",`"object`":`"event_object`"}
"@.Trim()
}

$payload = @"
{`"id`":`"$idJson`",`"object`":`"event`",`"api_version`":`"2024-06-20`",`"created`":$Created,`"type`":`"$typeJson`",`"data`":{`"object`":$object},`"livemode`":false,`"pending_webhooks`":1,`"request`":null}
"@.Trim()
$payload = $payload -replace "`r`n", "`n" -replace "`r", "`n"

$timestamp = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$signed = "{0}.{1}" -f $timestamp, $payload
$hmac = New-Object System.Security.Cryptography.HMACSHA256
$hmac.Key = [System.Text.Encoding]::UTF8.GetBytes($Secret)
$hash = $hmac.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($signed))
$hex = ($hash | ForEach-Object { $_.ToString("x2") }) -join ""
$header = "t=$timestamp,v1=$hex"

if ($DryRun) {
    $stdout = [Console]::OpenStandardOutput()
    $encoding = New-Object System.Text.UTF8Encoding $false
    $writer = New-Object System.IO.StreamWriter($stdout, $encoding)
    $writer.NewLine = "`n"
    $writer.WriteLine($header)
    $writer.WriteLine("---")
    $writer.Write($payload)
    $writer.Flush()
    exit 0
}

$bytes = [System.Text.Encoding]::UTF8.GetBytes($payload)
try {
    $response = Invoke-WebRequest -Uri $Url -Method POST -Body $bytes -ContentType "application/json; charset=utf-8" -Headers @{ "Stripe-Signature" = $header } -UseBasicParsing
    Write-Output ([int]$response.StatusCode)
    exit 0
}
catch {
    $web = $_.Exception.Response
    if ($null -ne $web) {
        Write-Output ([int]$web.StatusCode)
        exit 1
    }
    Write-Output "Request failed."
    exit 1
}
