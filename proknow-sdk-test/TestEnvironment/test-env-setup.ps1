function Invoke-Url {
    param (
        [string]$Uri,
        [hashtable]$Headers = @{},
        [string]$Body = "",
        [string]$Method = "GET"
    )
    $attempts = 0
    $maxAttempts = 30

    do {
        $attempts++
        try {
            $params =@{
                Uri = $Uri
                Method = $Method
                Headers = $Headers
                TimeoutSec = 10
                UseBasicParsing = $true
            }
            if ($Body -ne "") {
                $params.Add("Body", $Body)
            }
            $response = Invoke-WebRequest @params
            return $response
        } catch {
            if ($attempts -eq $maxAttempts) {
                Write-Host "Failed to call $Uri" -ForegroundColor Red
                throw
            }
            Start-Sleep -Seconds 1
        }
    } while ($attempts -lt $maxAttempts)
}

# Step 1: Check if config.json file exists
Write-Host "Checking for config files..." -ForegroundColor Cyan
$configPath = Join-Path -Path $PSScriptRoot -ChildPath "pk-etc/config.json"
if (-not (Test-Path $configPath)) {
    Write-Host "PK config file not found at $configPath" -ForegroundColor Red
    exit 1
}
$rtvConfigPath = Join-Path -Path $PSScriptRoot -ChildPath "rtv-etc/config.json"
if (-not (Test-Path $rtvConfigPath)) {
    Write-Host "RTV config file not found at $rtvConfigPath" -ForegroundColor Red
    exit 1
}
$efConfigPath = Join-Path -Path $PSScriptRoot -ChildPath "ef-etc/config.json"
if (-not (Test-Path $efConfigPath)) {
    Write-Host "EF config file not found at $efConfigPath" -ForegroundColor Red
    exit 1
}

# Step 2: Get accessKeyId and secretAccessKey from pk-config.json
Write-Host "Reading config file..." -ForegroundColor Cyan
$config = Get-Content $configPath | ConvertFrom-Json
$accessKeyId = $config.security.accessKeyId
$secretAccessKey = $config.security.secretAccessKey

# Step 3: Call GET http://localhost:3021/api/status
Write-Host "Checking that ProKnow and RTV are running..." -ForegroundColor Cyan
$statusResponse = Invoke-Url -Uri "http://localhost:3021/api/status"
if ($statusResponse.StatusCode -ne 200) {
    Write-Host "Failed to get status of ProKnow. Make sure to run 'docker-compose up -d' first. Status code: $($statusResponse.StatusCode)" -ForegroundColor Red
    exit 1
}
$statusResponse = Invoke-Url -Uri "http://localhost:8999/status"
if ($statusResponse.StatusCode -ne 200) {
    Write-Host "Failed to get status of RTV. Make sure to run 'docker-compose up -d' first. Status code: $($statusResponse.StatusCode)" -ForegroundColor Red
    exit 1
}

# Step 4: Call GET http://localhost:3021/api/organizations using Basic Auth
Write-Host "Checking for existing organizations..." -ForegroundColor Cyan
$basicAuth = [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("$($accessKeyId):$($secretAccessKey)"))
$headers = @{
    Authorization = "Basic $basicAuth"
}
$organizationsResponse = Invoke-Url -Uri "http://localhost:3021/api/organizations" -Headers $headers
if ($organizationsResponse.StatusCode -ne 200) {
    Write-Host "Failed to get list of existing organizations from ProKnow. Status code: $($organizationsResponse.StatusCode)" -ForegroundColor Red
    exit 1
}

# Step 5: Check if organization ".NET SDK Testing" exists
Write-Host "Checking for .NET SDK Testing organization..." -ForegroundColor Cyan
$organizations = $organizationsResponse.Content | ConvertFrom-Json
$orgExists = $organizations | Where-Object { $_.name -eq ".NET SDK Testing" }
if ($orgExists) {
    Write-Host "`.NET SDK Testing organization already exists. Exiting." -ForegroundColor Yellow
    Write-Output $orgExists
    exit 0
}

# Step 6: Call POST http://localhost:3021/api/organizations using Basic Auth
Write-Host "Creating .NET SDK Testing organization..." -ForegroundColor Cyan
$body = @{
    subdomain = "pk-test"
    name = ".NET SDK Testing"
    user = @{
        email = "admin@proknow.com"
        name = "Administrator"
        password = "Focus1.1"
        api_key = @{
            name = ".NET SDK Testing API Key"
        }
    }
} | ConvertTo-Json

$headers = @{
    Authorization = "Basic $basicAuth"
    "Content-Type" = "application/json"
}

$newOrgResponse = Invoke-Url -Uri "http://localhost:3021/api/organizations" -Method Post -Body $body -Headers $headers
if ($newOrgResponse.StatusCode -ne 200) {
    Write-Host "Failed to create organization for SDK testing. Status code: $($newOrgResponse.StatusCode)" -ForegroundColor Red
    exit 1
}

# Step 7: Record apiKeyId and apiKeySecret
Write-Host "Organization created successfully." -ForegroundColor Green
$newOrgContent = $newOrgResponse.Content | ConvertFrom-Json
$apiKeyId = $newOrgContent.user.api_key.id
$apiKeySecret = $newOrgContent.user.api_key.secret

# Step 8: Write credentials to credentials.json
Write-Host "Writing credentials to credentials.json..." -ForegroundColor Cyan
$credentialsPath = "credentials.json"
if (Test-Path $credentialsPath) {
    Remove-Item $credentialsPath -Force
}

$credentials = @{
    id = $apiKeyId
    secret = $apiKeySecret
} | ConvertTo-Json
$credentials | Out-File -FilePath $credentialsPath -Encoding UTF8

Write-Host "Credentials written to $($PWD.Path)\$credentialsPath" -ForegroundColor Cyan

Write-Host "NOTE: Be sure to update your .runsettings file with the location of the credentials.json file" -ForegroundColor Yellow
