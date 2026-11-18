# Shared helpers dot-sourced by the other scripts.
$script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$script:PublishDir = Join-Path $RepoRoot 'artifacts/publish'
$script:ApiProject = Join-Path $RepoRoot 'src/MultiLedger.Api/MultiLedger.Api.csproj'

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

function Write-Step([string]$Message) {
    Write-Host "`n==> $Message" -ForegroundColor Cyan
}

function Assert-Command([string]$Name, [string]$Hint) {
    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) {
        throw "'$Name' was not found on PATH. $Hint"
    }
}

function Invoke-Checked([scriptblock]$Block, [string]$What) {
    & $Block
    if ($LASTEXITCODE -ne 0) { throw "$What failed with exit code $LASTEXITCODE." }
}

function New-SigningKey {
    $bytes = New-Object byte[] 48
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    return [Convert]::ToBase64String($bytes)
}

<# Writes appsettings.Production.json with a random JWT key, unless one already exists (keys must survive redeploys). #>
function Initialize-ProductionSettings([string]$TargetDir, [hashtable]$Extra = @{}) {
    $file = Join-Path $TargetDir 'appsettings.Production.json'
    if (Test-Path $file) {
        Write-Host "Keeping existing $file"
        return
    }
    $settings = [ordered]@{
        Jwt = @{ SigningKey = (New-SigningKey) }
    }
    foreach ($k in $Extra.Keys) { $settings[$k] = $Extra[$k] }
    $settings | ConvertTo-Json -Depth 5 | Out-File -Encoding utf8 $file
    Write-Host "Generated $file with a new random JWT signing key"
}

function Wait-ForHealth([string]$Url, [int]$TimeoutSeconds = 60) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        try {
            $r = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 5
            if ($r.StatusCode -eq 200) { return $true }
        } catch { Start-Sleep -Milliseconds 750 }
    }
    return $false
}
