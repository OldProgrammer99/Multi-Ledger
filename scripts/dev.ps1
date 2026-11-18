<#
.SYNOPSIS
    Starts the API (dotnet watch, http://localhost:5170) and the Vite dev server (http://localhost:5173)
    in two windows for local development. Browse to http://localhost:5173.
#>
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/common.ps1"

Push-Location (Join-Path $RepoRoot 'client')
try { if (-not (Test-Path node_modules)) { npm ci --no-fund --no-audit } } finally { Pop-Location }

Start-Process powershell -ArgumentList '-NoExit', '-Command', "Set-Location '$RepoRoot'; dotnet watch --project src/MultiLedger.Api run --launch-profile http"
Start-Process powershell -ArgumentList '-NoExit', '-Command', "Set-Location '$RepoRoot/client'; npm run dev"
Write-Host 'API:    http://localhost:5170'
Write-Host 'Client: http://localhost:5173  (proxies /api to the API)'
