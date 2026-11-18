<#
.SYNOPSIS
    Tests, builds and deploys MultiLedger. Deployment is ABORTED if any test fails.

.DESCRIPTION
    Targets:
      Local  - Runs the app on this machine with Kestrel (default http://localhost:5080).
               The SQLite database in <DeployPath>/App_Data is preserved across deployments.
      IIS    - Deploys to an IIS site (requires Administrator and the ASP.NET Core Hosting Bundle).
      Azure  - Deploys to Azure App Service with the Azure CLI (requires 'az login').

.EXAMPLE
    ./scripts/deploy.ps1 -Target Local
    ./scripts/deploy.ps1 -Target IIS -SiteName MultiLedger -Port 8080
    ./scripts/deploy.ps1 -Target Azure -ResourceGroup rg-multiledger -AppName multiledger-prod -SqlConnectionString "<conn>"
#>
[CmdletBinding()]
param(
    [ValidateSet('Local', 'IIS', 'Azure')]
    [string]$Target = 'Local',

    # Local
    [string]$DeployPath = '',
    [int]$Port = 5080,

    # IIS
    [string]$SiteName = 'MultiLedger',
    [string]$IisPath = 'C:\inetpub\MultiLedger',

    # Azure
    [string]$ResourceGroup = '',
    [string]$AppName = '',
    [string]$Location = 'eastus',
    [string]$PlanSku = 'B1',

    # Optional: use SQL Server instead of SQLite (recommended for production / Azure)
    [string]$SqlConnectionString = ''
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/common.ps1"
$started = Get-Date

# ---------------------------------------------------------------------------
# 1. Quality gate: every test must pass before anything is deployed.
# ---------------------------------------------------------------------------
Write-Step 'Running all tests (deployment gate)'
& (Join-Path $PSScriptRoot 'test.ps1') -Configuration Release
if ($LASTEXITCODE -ne 0) {
    Write-Host "`nDEPLOYMENT ABORTED: tests failed. Nothing was deployed." -ForegroundColor Red
    exit 1
}

# ---------------------------------------------------------------------------
# 2. Build the deployable package.
# ---------------------------------------------------------------------------
& (Join-Path $PSScriptRoot 'build.ps1') -Configuration Release
if (-not $?) { throw 'Build failed.' }

$dbSettings = @{}
if ($SqlConnectionString) {
    $dbSettings = @{ Database = @{ Provider = 'SqlServer' }; ConnectionStrings = @{ Default = $SqlConnectionString } }
}

function Copy-Release([string]$Destination) {
    # Mirror the package but never delete runtime data or the production settings/key.
    New-Item -ItemType Directory -Force $Destination | Out-Null
    # Excluded names are neither copied nor purged from the destination by /MIR.
    $robocopyArgs = @($PublishDir, $Destination, '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP',
                      '/XD', 'App_Data', 'logs',
                      '/XF', 'appsettings.Production.json', 'multiledger.pid')
    & robocopy @robocopyArgs | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed with exit code $LASTEXITCODE" }
    $global:LASTEXITCODE = 0
}

switch ($Target) {
    # -----------------------------------------------------------------------
    'Local' {
        if (-not $DeployPath) { $DeployPath = Join-Path $RepoRoot 'artifacts/deploy/local' }
        $pidFile = Join-Path $DeployPath 'multiledger.pid'

        Write-Step "Stopping any running local instance"
        & (Join-Path $PSScriptRoot 'stop-local.ps1') -DeployPath $DeployPath

        Write-Step "Deploying to $DeployPath"
        Copy-Release $DeployPath
        Initialize-ProductionSettings $DeployPath $dbSettings
        New-Item -ItemType Directory -Force (Join-Path $DeployPath 'logs') | Out-Null

        Write-Step "Starting MultiLedger on http://localhost:$Port"
        $env:ASPNETCORE_ENVIRONMENT = 'Production'
        $env:ASPNETCORE_URLS = "http://localhost:$Port"
        $env:Security__UseHttpsRedirection = 'false'   # local HTTP only; use IIS/Azure/reverse proxy for TLS
        # Launch via ShellExecute (no handle inheritance) so this script can exit while the server keeps running.
        $proc = Start-Process -FilePath 'cmd.exe' -WorkingDirectory $DeployPath -WindowStyle Hidden -PassThru `
            -ArgumentList '/c dotnet MultiLedger.Api.dll 1>>logs\stdout.log 2>>logs\stderr.log'
        $proc.Id | Out-File -Encoding ascii $pidFile

        if (-not (Wait-ForHealth "http://localhost:$Port/health" 60)) {
            Get-Content (Join-Path $DeployPath 'logs/stderr.log') -ErrorAction SilentlyContinue | Select-Object -Last 30
            throw "Smoke test failed: http://localhost:$Port/health did not respond. See $DeployPath/logs."
        }
        $index = Invoke-WebRequest -Uri "http://localhost:$Port/" -UseBasicParsing
        if ($index.Content -notmatch '<div id="root">') { throw 'Smoke test failed: the web client was not served.' }
        Write-Host "Smoke test passed (health + web client). PID $($proc.Id)" -ForegroundColor Green
        Write-Host "Open http://localhost:$Port   |   Stop with ./scripts/stop-local.ps1" -ForegroundColor Green
    }

    # -----------------------------------------------------------------------
    'IIS' {
        $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
        if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
            throw 'IIS deployment must be run from an elevated (Administrator) PowerShell.'
        }
        Import-Module WebAdministration -ErrorAction Stop
        if (-not (Test-Path 'HKLM:\SOFTWARE\Microsoft\IIS Extensions\IIS AspNetCore Module V2')) {
            throw 'ASP.NET Core Hosting Bundle (ANCM V2) not found. Install it from https://dotnet.microsoft.com/download/dotnet/10.0'
        }

        $pool = $SiteName
        if (-not (Test-Path "IIS:\AppPools\$pool")) {
            Write-Step "Creating app pool $pool"
            New-WebAppPool -Name $pool | Out-Null
            Set-ItemProperty "IIS:\AppPools\$pool" -Name managedRuntimeVersion -Value ''
        }

        Write-Step "Stopping app pool $pool"
        if ((Get-WebAppPoolState -Name $pool).Value -ne 'Stopped') { Stop-WebAppPool -Name $pool; Start-Sleep -Seconds 3 }

        Write-Step "Deploying to $IisPath"
        Copy-Release $IisPath
        Initialize-ProductionSettings $IisPath $dbSettings
        $appData = Join-Path $IisPath 'App_Data'
        New-Item -ItemType Directory -Force $appData, (Join-Path $IisPath 'logs') | Out-Null
        & icacls $appData /grant "IIS AppPool\${pool}:(OI)(CI)M" /T | Out-Null
        & icacls (Join-Path $IisPath 'appsettings.Production.json') /inheritance:r /grant:r "Administrators:F" "SYSTEM:F" "IIS AppPool\${pool}:R" | Out-Null

        if (-not (Get-Website -Name $SiteName)) {
            Write-Step "Creating IIS site $SiteName on port $Port"
            New-Website -Name $SiteName -PhysicalPath $IisPath -ApplicationPool $pool -Port $Port | Out-Null
        }

        Start-WebAppPool -Name $pool
        if (-not (Wait-ForHealth "http://localhost:$Port/health" 90)) { throw "Smoke test failed: http://localhost:$Port/health" }
        Write-Host "Deployed to IIS: http://localhost:$Port  (bind HTTPS + certificate in IIS Manager for production)" -ForegroundColor Green
    }

    # -----------------------------------------------------------------------
    'Azure' {
        Assert-Command az 'Install the Azure CLI: winget install Microsoft.AzureCLI, then run az login.'
        if (-not $ResourceGroup -or -not $AppName) { throw 'Azure deployment requires -ResourceGroup and -AppName.' }
        az account show --only-show-errors | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Not logged in to Azure. Run 'az login' first." }

        Write-Step "Ensuring resource group $ResourceGroup and App Service $AppName"
        Invoke-Checked { az group create -n $ResourceGroup -l $Location --only-show-errors -o none } 'az group create'
        $planName = "$AppName-plan"
        az appservice plan show -g $ResourceGroup -n $planName -o none 2>$null
        if ($LASTEXITCODE -ne 0) {
            Invoke-Checked { az appservice plan create -g $ResourceGroup -n $planName --sku $PlanSku --is-linux --only-show-errors -o none } 'az appservice plan create'
        }
        az webapp show -g $ResourceGroup -n $AppName -o none 2>$null
        if ($LASTEXITCODE -ne 0) {
            Invoke-Checked { az webapp create -g $ResourceGroup -p $planName -n $AppName --runtime 'DOTNETCORE:10.0' --only-show-errors -o none } 'az webapp create'
        }
        Invoke-Checked { az webapp update -g $ResourceGroup -n $AppName --https-only true -o none } 'az webapp update'

        # Generate the JWT signing key only once so existing sessions survive redeploys.
        $existing = az webapp config appsettings list -g $ResourceGroup -n $AppName --query "[?name=='Jwt__SigningKey'].name" -o tsv
        $settings = @('ASPNETCORE_ENVIRONMENT=Production')
        if (-not $existing) { $settings += "Jwt__SigningKey=$(New-SigningKey)" }
        if ($SqlConnectionString) {
            $settings += @('Database__Provider=SqlServer', "ConnectionStrings__Default=$SqlConnectionString")
        } else {
            Write-Warning 'No -SqlConnectionString given: using SQLite on the App Service file share (/home/data). Use Azure SQL for production.'
            $settings += @('Database__Provider=Sqlite', 'ConnectionStrings__Default=Data Source=/home/data/multiledger.db')
        }
        Invoke-Checked { az webapp config appsettings set -g $ResourceGroup -n $AppName --settings @settings -o none } 'az appsettings set'

        Write-Step 'Uploading package'
        $zip = Join-Path $RepoRoot 'artifacts/multiledger.zip'
        Invoke-Checked { az webapp deploy -g $ResourceGroup -n $AppName --src-path $zip --type zip --restart true -o none } 'az webapp deploy'

        $url = "https://$AppName.azurewebsites.net"
        if (-not (Wait-ForHealth "$url/health" 180)) { throw "Smoke test failed: $url/health" }
        Write-Host "Deployed to Azure: $url" -ForegroundColor Green
    }
}

Write-Host ("Deployment completed in {0:n0}s." -f ((Get-Date) - $started).TotalSeconds) -ForegroundColor Green
