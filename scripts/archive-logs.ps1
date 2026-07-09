# archive-logs.ps1 — Log Archive for DeepCharts Portable
# Layer 3: Preserves all logs for diagnosis
# Copies logs to logs/YYYY-MM-DD/ and optionally commits to GitHub

param(
    [switch]$Commit,        # Commit logs to GitHub
    [int]$KeepDays = 30     # Days to keep archived logs
)

$ErrorActionPreference = "Continue"
$rootDir = Split-Path -Parent $PSScriptRoot
$logDir = Join-Path $rootDir "logs"
$date = Get-Date -Format "yyyy-MM-dd"
$archiveDir = Join-Path $logDir $date

Write-Host "`n========================================" -ForegroundColor Cyan
Write-Host " DeepCharts Log Archive" -ForegroundColor Cyan
Write-Host "========================================`n" -ForegroundColor Cyan

# Create archive directory
if (-not (Test-Path $archiveDir)) {
    New-Item -ItemType Directory -Path $archiveDir -Force | Out-Null
    Write-Host "Created archive directory: $archiveDir" -ForegroundColor Gray
}

$copiedFiles = @()

# ============================================
# 1. Proxy Logs
# ============================================
Write-Host "[1/4] Archiving proxy logs..." -ForegroundColor White
$proxyLogDir = Join-Path $rootDir "proxy\mitm"
if (Test-Path $proxyLogDir) {
    $proxyLogs = Get-ChildItem -Path $proxyLogDir -Filter "bridge_mitm_*.log" -ErrorAction SilentlyContinue
    foreach ($log in $proxyLogs) {
        $dst = Join-Path $archiveDir "proxy_$($log.Name)"
        Copy-Item $log.FullName $dst -Force
        $copiedFiles += "proxy_$($log.Name)"
        Write-Host "  Copied: $($log.Name)" -ForegroundColor Gray
    }
    # Also copy the current proxy log if it exists
    $currentProxyLog = Join-Path $proxyLogDir "bridge_mitm.log"
    if (Test-Path $currentProxyLog) {
        $dst = Join-Path $archiveDir "proxy_current.log"
        Copy-Item $currentProxyLog $dst -Force
        $copiedFiles += "proxy_current.log"
    }
}

# ============================================
# 2. Bridge Logs
# ============================================
Write-Host "[2/4] Archiving bridge logs..." -ForegroundColor White
$bridgeLogDir = "$env:APPDATA\Volumetrica"
if (Test-Path $bridgeLogDir) {
    $bridgeLogs = Get-ChildItem -Path $bridgeLogDir -Filter "VolBridge_*.log" -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 5
    foreach ($log in $bridgeLogs) {
        $dst = Join-Path $archiveDir "bridge_$($log.Name)"
        Copy-Item $log.FullName $dst -Force
        $copiedFiles += "bridge_$($log.Name)"
        Write-Host "  Copied: $($log.Name)" -ForegroundColor Gray
    }
}

# ============================================
# 3. Core Logs
# ============================================
Write-Host "[3/4] Archiving core logs..." -ForegroundColor White
$coreLogDir = "$env:APPDATA\Deepchart"
if (Test-Path $coreLogDir) {
    $coreLogs = Get-ChildItem -Path $coreLogDir -Filter "*.log" -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 5
    foreach ($log in $coreLogs) {
        $dst = Join-Path $archiveDir "core_$($log.Name)"
        Copy-Item $log.FullName $dst -Force
        $copiedFiles += "core_$($log.Name)"
        Write-Host "  Copied: $($log.Name)" -ForegroundColor Gray
    }
}

# ============================================
# 4. Diagnostic Logs
# ============================================
Write-Host "[4/4] Archiving diagnostic logs..." -ForegroundColor White
$diagnosticLogs = @("validate.log", "health-check.log")
foreach ($logName in $diagnosticLogs) {
    $src = Join-Path $logDir $logName
    if (Test-Path $src) {
        $dst = Join-Path $archiveDir $logName
        Copy-Item $src $dst -Force
        $copiedFiles += $logName
        Write-Host "  Copied: $logName" -ForegroundColor Gray
    }
}

# ============================================
# Summary
# ============================================
Write-Host "`n========================================" -ForegroundColor Cyan
Write-Host " Archive Summary" -ForegroundColor Cyan
Write-Host "========================================`n" -ForegroundColor Cyan

Write-Host "Date: $date" -ForegroundColor White
Write-Host "Files archived: $($copiedFiles.Count)" -ForegroundColor White
Write-Host "Location: $archiveDir" -ForegroundColor White

if ($copiedFiles.Count -gt 0) {
    Write-Host "`nArchived files:" -ForegroundColor Gray
    foreach ($f in $copiedFiles) {
        Write-Host "  - $f" -ForegroundColor Gray
    }
} else {
    Write-Host "`nNo log files found to archive." -ForegroundColor Yellow
}

# ============================================
# Commit to GitHub (optional)
# ============================================
if ($Commit -and $copiedFiles.Count -gt 0) {
    Write-Host "`nCommitting logs to GitHub..." -ForegroundColor White
    
    # Copy archive to logic repo
    $logicArchiveDir = Join-Path (Split-Path -Parent $rootDir) "logic\logs\$date"
    if (-not (Test-Path $logicArchiveDir)) {
        New-Item -ItemType Directory -Path $logicArchiveDir -Force | Out-Null
    }
    
    Copy-Item "$archiveDir\*" $logicArchiveDir -Force -Recurse
    
    # Commit to logic repo
    $logicDir = Split-Path -Parent $rootDir
    if (Test-Path "$logicDir\.git") {
        Push-Location $logicDir
        git add "logs/$date/" 2>&1 | Out-Null
        $commitMsg = "Log archive: $date`n`n- Files: $($copiedFiles.Count)"
        git commit -m $commitMsg 2>&1 | Out-Null
        git push 2>&1 | Out-Null
        Pop-Location
        Write-Host "Logs committed to GitHub" -ForegroundColor Green
    } else {
        Write-Host "Logic repo not found at $logicDir" -ForegroundColor Yellow
    }
}

# ============================================
# Cleanup old archives
# ============================================
Write-Host "`nCleaning up archives older than $KeepDays days..." -ForegroundColor Gray
$cutoffDate = (Get-Date).AddDays(-$KeepDays)
$oldArchives = Get-ChildItem -Path $logDir -Directory -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match '^\d{4}-\d{2}-\d{2}$' -and $_.CreationTime -lt $cutoffDate }

foreach ($old in $oldArchives) {
    Remove-Item $old.FullName -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "  Removed: $($old.Name)" -ForegroundColor Gray
}

Write-Host "`nLog archive complete." -ForegroundColor Green
