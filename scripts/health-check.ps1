# health-check.ps1 — Health Check for DeepCharts Portable
# Layer 2: Detects issues after startup and auto-restarts broken components
# Run after DeepCharts starts to verify everything is working

param(
    [switch]$AutoFix,       # Auto-restart broken components (default: true)
    [int]$WaitSeconds = 15  # Seconds to wait before checking
)

$ErrorActionPreference = "Continue"
$rootDir = Split-Path -Parent $PSScriptRoot
$logDir = Join-Path $rootDir "logs"
if (-not (Test-Path $logDir)) { New-Item -ItemType Directory -Path $logDir -Force | Out-Null }
$logFile = Join-Path $logDir "health-check.log"

$timestamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
$issues = @()
$fixes = @()

function Log {
    param([string]$Message, [string]$Level = "INFO")
    $line = "[$timestamp] [$Level] $Message"
    Add-Content -Path $logFile -Value $line -ErrorAction SilentlyContinue
    if ($Level -eq "ERROR") { Write-Host $line -ForegroundColor Red }
    elseif ($Level -eq "WARN") { Write-Host $line -ForegroundColor Yellow }
    elseif ($Level -eq "FIX") { Write-Host $line -ForegroundColor Green }
    else { Write-Host $line }
}

function Add-Issue {
    param([string]$Check, [string]$Detail)
    $script:issues += @{ Check = $Check; Detail = $Detail }
    Log "FAIL: $Check — $Detail" "ERROR"
}

function Add-Fix {
    param([string]$Check, [string]$Detail)
    $script:fixes += @{ Check = $Check; Detail = $Detail }
    Log "FIXED: $Check — $Detail" "FIX"
}

Write-Host "`n========================================" -ForegroundColor Cyan
Write-Host " DeepCharts Health Check" -ForegroundColor Cyan
Write-Host "========================================`n" -ForegroundColor Cyan
Log "Starting health check"

# Wait for components to initialize
Write-Host "Waiting $WaitSeconds seconds for components to initialize..." -ForegroundColor Gray
Start-Sleep -Seconds $WaitSeconds

# ============================================
# CHECK 1: Bridge IPC Ports
# ============================================
Write-Host "[1/4] Checking Bridge IPC ports..." -ForegroundColor White
$bridgePorts = @(1100, 1101, 1102, 1103)
$missingPorts = @()

foreach ($port in $bridgePorts) {
    $listening = netstat -ano | Select-String ":$port\s" | Select-String "LISTENING"
    if (-not $listening) {
        $missingPorts += $port
    }
}

if ($missingPorts.Count -gt 0) {
    Add-Issue "Bridge not listening on ports $($missingPorts -join ', ')" "Bridge may be hung or not started"
    
    if ($AutoFix) {
        Log "Attempting to restart Bridge..." "WARN"
        # Find and kill existing bridge
        $bridgeProc = Get-Process -Name "VolumetricaBridge" -ErrorAction SilentlyContinue
        if ($bridgeProc) {
            Stop-Process -Name "VolumetricaBridge" -Force -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 3
        }
        
        # Restart bridge
        $bridgeExe = Join-Path $rootDir "app\bridge\VolumetricaBridge.exe"
        if (Test-Path $bridgeExe) {
            Start-Process -FilePath $bridgeExe -WorkingDirectory (Join-Path $rootDir "app\bridge") -WindowStyle Minimized
            Start-Sleep -Seconds 10
            
            # Verify ports are now listening
            $stillMissing = @()
            foreach ($port in $missingPorts) {
                $listening = netstat -ano | Select-String ":$port\s" | Select-String "LISTENING"
                if (-not $listening) { $stillMissing += $port }
            }
            
            if ($stillMissing.Count -eq 0) {
                Add-Fix "Bridge restart" "All IPC ports now listening"
            } else {
                Add-Issue "Bridge restart failed" "Ports $($stillMissing -join ', ') still not listening"
            }
        } else {
            Add-Issue "Bridge exe not found" "$bridgeExe does not exist"
        }
    }
} else {
    Log "Bridge IPC ports OK: 1100-1103 LISTENING" "INFO"
}

# ============================================
# CHECK 2: Core Process
# ============================================
Write-Host "[2/4] Checking Core process..." -ForegroundColor White
$coreProc = Get-Process -Name "Deepchart.Core" -ErrorAction SilentlyContinue
if (-not $coreProc) {
    Add-Issue "Core process not running" "Deepchart.Core.exe is not running"
    
    if ($AutoFix) {
        Log "Attempting to restart Core..." "WARN"
        $coreExe = Join-Path $rootDir "app\Deepchart.Core.exe"
        if (Test-Path $coreExe) {
            Start-Process -FilePath $coreExe -WorkingDirectory (Join-Path $rootDir "app") -WindowStyle Minimized
            Start-Sleep -Seconds 5
            
            $coreProc = Get-Process -Name "Deepchart.Core" -ErrorAction SilentlyContinue
            if ($coreProc) {
                Add-Fix "Core restart" "Core process now running (PID: $($coreProc.Id))"
            } else {
                Add-Issue "Core restart failed" "Deepchart.Core.exe still not running"
            }
        } else {
            Add-Issue "Core exe not found" "$coreExe does not exist"
        }
    }
} else {
    Log "Core process OK: PID $($coreProc.Id)" "INFO"
}

# ============================================
# CHECK 3: Recent Data Files (candles forming)
# ============================================
Write-Host "[3/4] Checking for recent data files..." -ForegroundColor White
$dataDir = "$env:LOCALAPPDATA\Deepchart\Database"
if (Test-Path $dataDir) {
    $recentFiles = Get-ChildItem -Path $dataDir -Recurse -Filter "*.data" -ErrorAction SilentlyContinue |
        Where-Object { $_.LastWriteTime -gt (Get-Date).AddMinutes(-10) }
    
    if ($recentFiles.Count -eq 0) {
        Add-Issue "No recent .data files" "No data files modified in last 10 minutes — candles may not be forming"
        Log "WARN: Check if Core is receiving tick data" "WARN"
    } else {
        Log "Data files OK: $($recentFiles.Count) files modified in last 10 minutes" "INFO"
        foreach ($f in $recentFiles | Select-Object -First 3) {
            Log "  Recent: $($f.Name) ($($f.LastWriteTime))" "INFO"
        }
    }
} else {
    Log "WARN: Data directory not found at $dataDir" "WARN"
}

# ============================================
# CHECK 4: Error Dialogs
# ============================================
Write-Host "[4/4] Checking for stuck error dialogs..." -ForegroundColor White
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class Win32 {
    [DllImport("user32.dll")]
    public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")]
    public static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder lpString, int nMaxCount);
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
}
"@

$dialogTitles = @("Error", "Exception", "Unhandled Exception", "Microsoft .NET Framework")
$foundDialogs = @()

Win32::EnumWindows({
    param($hWnd, $lParam)
    $sb = New-Object System.Text.StringBuilder 256
    [Win32]::GetWindowText($hWnd, $sb, 256) | Out-Null
    $title = $sb.ToString()
    foreach ($dialogTitle in $dialogTitles) {
        if ($title -like "*$dialogTitle*") {
            $script:foundDialogs += @{ Handle = $hWnd; Title = $title }
        }
    }
    return $true
}, [IntPtr]::Zero) | Out-Null

if ($foundDialogs.Count -gt 0) {
    Add-Issue "Found $($foundDialogs.Count) error dialog(s)" "Dialogs may be blocking component initialization"
    
    if ($AutoFix) {
        foreach ($dialog in $foundDialogs) {
            Log "Closing dialog: $($dialog.Title)" "WARN"
            # Try to find and click OK button
            $buttonHandle = [Win32]::FindWindow([IntPtr]::Zero, "OK")
            if ($buttonHandle -ne [IntPtr]::Zero) {
                [Win32]::SendMessage($buttonHandle, 0x00F5, 0, 0) | Out-Null  # BM_CLICK
                Add-Fix "Dialog closed" "Clicked OK on: $($dialog.Title)"
            }
        }
    }
} else {
    Log "No error dialogs found" "INFO"
}

# ============================================
# Summary
# ============================================
Write-Host "`n========================================" -ForegroundColor Cyan
Write-Host " Health Check Summary" -ForegroundColor Cyan
Write-Host "========================================`n" -ForegroundColor Cyan

if ($issues.Count -eq 0) {
    Write-Host "ALL CHECKS PASSED — System is healthy" -ForegroundColor Green
    Log "All checks passed — system is healthy" "INFO"
} else {
    Write-Host "ISSUES FOUND: $($issues.Count)" -ForegroundColor Red
    foreach ($issue in $issues) {
        Write-Host "  - $($issue.Check): $($issue.Detail)" -ForegroundColor Red
    }
    if ($fixes.Count -gt 0) {
        Write-Host "`nFIXES APPLIED: $($fixes.Count)" -ForegroundColor Green
        foreach ($fix in $fixes) {
            Write-Host "  + $($fix.Check): $($fix.Detail)" -ForegroundColor Green
        }
    }
}

Write-Host "`nLog saved to: $logFile" -ForegroundColor Gray
Log "Health check complete: $($issues.Count) issues, $($fixes.Count) fixes" "INFO"

if ($issues.Count -gt 0 -and $fixes.Count -lt $issues.Count) {
    exit 1
} else {
    exit 0
}
