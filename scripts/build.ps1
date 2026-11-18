<#
.SYNOPSIS
    Produces a self-contained deployable package: the API plus the compiled React client in wwwroot.
.OUTPUTS
    artifacts/publish/         - the published application
    artifacts/multiledger.zip  - the same, zipped (for Azure / manual deployment)
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$Runtime = ''   # e.g. win-x64 or linux-x64; blank = framework-dependent, portable
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/common.ps1"

Assert-Command dotnet 'Install the .NET 10 SDK.'
Assert-Command npm 'Install Node.js 26+.'

Write-Step 'Building React client'
Push-Location (Join-Path $RepoRoot 'client')
try {
    Invoke-Checked { npm ci --no-fund --no-audit } 'npm ci'
    Invoke-Checked { npm run build } 'Client build'
}
finally { Pop-Location }

Write-Step "Publishing API ($Configuration)"
if (Test-Path $PublishDir) { Remove-Item -Recurse -Force $PublishDir }
$publishArgs = @('publish', $ApiProject, '-c', $Configuration, '-o', $PublishDir, '--nologo')
if ($Runtime) { $publishArgs += @('-r', $Runtime, '--self-contained', 'false') }
Invoke-Checked { dotnet @publishArgs } 'dotnet publish'

Write-Step 'Bundling client into wwwroot'
$wwwroot = Join-Path $PublishDir 'wwwroot'
New-Item -ItemType Directory -Force $wwwroot | Out-Null
Copy-Item -Recurse -Force (Join-Path $RepoRoot 'client/dist/*') $wwwroot

# Never ship development settings or local databases.
Remove-Item -Force -ErrorAction SilentlyContinue (Join-Path $PublishDir 'appsettings.Development.json')
Remove-Item -Recurse -Force -ErrorAction SilentlyContinue (Join-Path $PublishDir 'App_Data')

$zip = Join-Path $RepoRoot 'artifacts/multiledger.zip'
if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path (Join-Path $PublishDir '*') -DestinationPath $zip
Write-Host "Package ready: $PublishDir" -ForegroundColor Green
Write-Host "Zip:           $zip" -ForegroundColor Green
