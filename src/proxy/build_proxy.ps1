<#
.SYNOPSIS
    Build DeepCharts Proxy (Python → PyInstaller --onedir)
.DESCRIPTION
    Compiles the combined MITM + Vol Hist proxy into a single directory
    with DeepChartsProxy.exe entry point.
#>
param(
    [switch]$SkipInstall
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$entryPoint = Join-Path $PSScriptRoot "entrypoint.py"
$outputDir = Join-Path $PSScriptRoot "dist"

Write-Host "============================================" -ForegroundColor Cyan
Write-Host "  DeepCharts Proxy — PyInstaller Build" -ForegroundColor Cyan
Write-Host "============================================" -ForegroundColor Cyan

# Ensure PyInstaller
if (-not $SkipInstall) {
    $v = python -m PyInstaller --version 2>&1
    if (-not ($v -match "^\d")) {
        Write-Host "[*] Installing PyInstaller..." -ForegroundColor Yellow
        python -m pip install pyinstaller 2>&1 | Out-Null
    }
}

# Clean
@($outputDir, (Join-Path $PSScriptRoot "build"), (Join-Path $repoRoot "DeepChartsProxy.spec")) | ForEach-Object {
    if (Test-Path $_) { Remove-Item $_ -Recurse -Force -ErrorAction SilentlyContinue }
}

Write-Host "[*] Running PyInstaller (--onedir)..." -ForegroundColor White

python -m PyInstaller --onedir --name DeepChartsProxy `
    --distpath "$outputDir" `
    --paths "$repoRoot/proxy/mitm" `
    --paths "$repoRoot/proxy/cqg" `
    --paths "$repoRoot/proxy/cqg/common" `
    --paths "$repoRoot/proxy/cqg/WebAPI" `
    --clean --noconfirm `
    "$entryPoint"

$exe = "$outputDir/DeepChartsProxy/DeepChartsProxy.exe"
if (-not (Test-Path $exe)) { throw "PyInstaller build failed" }

$size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
$total = [math]::Round(((Get-ChildItem "$outputDir/DeepChartsProxy" -Recurse | Measure-Object Length -Sum).Sum / 1MB), 1)
Write-Host "[+] Proxy built: $exe ($size MB exe, $total MB total)" -ForegroundColor Green

# Clean spec/build artifacts
Remove-Item (Join-Path $repoRoot "DeepChartsProxy.spec") -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $PSScriptRoot "build") -Recurse -Force -ErrorAction SilentlyContinue
