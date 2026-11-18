<#
.SYNOPSIS
    Stops the instance started by 'deploy.ps1 -Target Local'.
#>
[CmdletBinding()]
param([string]$DeployPath = '')

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/common.ps1"
if (-not $DeployPath) { $DeployPath = Join-Path $RepoRoot 'artifacts/deploy/local' }
$pidFile = Join-Path $DeployPath 'multiledger.pid'

if (-not (Test-Path $pidFile)) {
    Write-Host 'No local instance is recorded as running.'
    return
}

$procId = [int](Get-Content $pidFile -Raw).Trim()
$proc = Get-Process -Id $procId -ErrorAction SilentlyContinue
if ($proc -and $proc.ProcessName -in @('cmd', 'dotnet')) {
    # Kill the launcher and its dotnet child process.
    & taskkill /PID $procId /T /F | Out-Null
    $proc.WaitForExit(10000) | Out-Null
    Start-Sleep -Seconds 1
    Write-Host "Stopped MultiLedger (PID $procId)."
} else {
    Write-Host "Process $procId is not running."
}
Remove-Item -Force $pidFile
