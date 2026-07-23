<#
.SYNOPSIS
    Root build script for DeepCharts Portable
.DESCRIPTION
    Orchestrates the full build: launcher compilation, payload staging,
    installer packaging, and optional code signing via Azure Trusted Signing.
#>

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path

Write-Host "============================================" -ForegroundColor Cyan
Write-Host "  DeepCharts Portable — Build" -ForegroundColor Cyan
Write-Host "============================================" -ForegroundColor Cyan

# Delegate to the installer build script
$installerBuild = Join-Path $repoRoot "installer" "build.ps1"
if (-not (Test-Path $installerBuild)) {
    throw "Installer build script not found at $installerBuild"
}

& $installerBuild @PSBoundParameters

Write-Host ""

function Sign-File {
    param([string]$Path)
    $signAccount = $env:AZURE_TRUSTED_SIGNING_ACCOUNT
    if (-not $signAccount) { Write-Host "Skipping signing (no Azure account configured)"; return }
    & signtool sign /fd SHA256 /tr "http://timestamp.digicert.com" /td SHA256 /v "$Path"
}
