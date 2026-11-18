<#
.SYNOPSIS
    Runs every unit/integration test suite (backend xUnit + frontend Vitest).
.DESCRIPTION
    Exits with a non-zero code if ANY test fails, so it can gate deployments and CI.
    Test result files (TRX + coverage) are written to artifacts/test-results.
.EXAMPLE
    ./scripts/test.ps1
    ./scripts/test.ps1 -Coverage
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$Coverage,
    [switch]$SkipFrontend,
    [switch]$SkipBackend
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/common.ps1"

$results = Join-Path $RepoRoot 'artifacts/test-results'
New-Item -ItemType Directory -Force $results | Out-Null
$failed = @()

if (-not $SkipBackend) {
    Write-Step "Backend tests (.NET, $Configuration)"
    Assert-Command dotnet 'Install the .NET 10 SDK: winget install Microsoft.DotNet.SDK.10'
    $testArgs = @('test', (Join-Path $RepoRoot 'MultiLedger.sln'), '-c', $Configuration,
              '--logger', 'trx;LogFileName=backend.trx', '--logger', 'console;verbosity=minimal',
              '--results-directory', $results)
    if ($Coverage) { $testArgs += @('--collect', 'XPlat Code Coverage') }
    & dotnet @testArgs
    if ($LASTEXITCODE -ne 0) { $failed += 'backend' }
}

if (-not $SkipFrontend) {
    Write-Step 'Frontend tests (Vitest)'
    Assert-Command npm 'Install Node.js 26+: winget install OpenJS.NodeJS.LTS'
    Push-Location (Join-Path $RepoRoot 'client')
    try {
        if (-not (Test-Path node_modules)) { npm ci --no-fund --no-audit; if ($LASTEXITCODE -ne 0) { throw 'npm ci failed' } }
        npm run typecheck
        if ($LASTEXITCODE -ne 0) { $failed += 'frontend-typecheck' }
        npx vitest run --reporter=default --reporter=junit --outputFile.junit="$results/frontend-junit.xml"
        if ($LASTEXITCODE -ne 0) { $failed += 'frontend' }
    }
    finally { Pop-Location }
}

if ($failed.Count -gt 0) {
    Write-Host "`nTESTS FAILED: $($failed -join ', ')" -ForegroundColor Red
    exit 1
}
Write-Host "`nALL TESTS PASSED" -ForegroundColor Green
exit 0
