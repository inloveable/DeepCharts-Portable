param(
    [switch]$Stop,
    [switch]$DryRun,
    [switch]$RestoreCqgHosts
)

# DeepCharts Portable - Rithmic mode launcher
# Starts ONLY VolumetricaBridge + Deepchart.Core. No CQG MITM proxy, no mock
# historical server, no hosts redirect, no CA certificate. Rithmic traffic
# goes straight to Rithmic (VolumetricaBridge.exe contains the RAPI client
# and app/bridge/rapiplus.dll ships in this repo).

$ErrorActionPreference = "Stop"
$REPO = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot "RithmicModeHelpers.psm1") -Force

$appDir    = Join-Path $REPO "app"
$bridgeDir = Join-Path $REPO "app\bridge"
$coreExe   = Join-Path $appDir  "Deepchart.Core.exe"
$bridgeExe = Join-Path $bridgeDir "VolumetricaBridge.exe"

# The packaged app\BridgeWrapper.exe is the legacy CQG launcher, not
# launcher\BridgeWrapper.cs: it starts the 443/12010 Python proxies and
# another Core process. Rithmic mode therefore starts the bridge directly.

$cqgHosts = @(Get-CqgHostDomains)

function Stop-DeepChartsProcesses {
    foreach ($name in @("Deepchart", "Deepchart.Core", "VolumetricaBridge", "BridgeWrapper")) {
        Get-Process -Name $name -ErrorAction SilentlyContinue | ForEach-Object {
            try {
                Write-Host "[*] Stopping $($_.ProcessName) PID $($_.Id)"
                Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
            } catch { }
        }
    }
    $pythonProcs = @(Get-CimInstance Win32_Process -Filter "Name='python.exe' OR Name='pythonw.exe'" -ErrorAction SilentlyContinue)
    foreach ($proc in $pythonProcs) {
        if (Test-CqgProxyCommandLine -CommandLine $proc.CommandLine) {
            try {
                Write-Host "[*] Stopping CQG proxy $($proc.Name) PID $($proc.ProcessId)"
                Stop-Process -Id $proc.ProcessId -Force -ErrorAction SilentlyContinue
            } catch { }
        }
    }
    Start-Sleep -Seconds 2
}

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $p  = New-Object Security.Principal.WindowsPrincipal($id)
    return $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if ($Stop) {
    Stop-DeepChartsProcesses
    Write-Host "[+] DeepCharts processes stopped."
    exit 0
}

# -- optional: remove the CQG hosts entries left behind by the CQG installer --
if ($RestoreCqgHosts) {
    if (-not (Test-Admin)) {
        Write-Host "[ERROR] -RestoreCqgHosts needs an elevated PowerShell." -ForegroundColor Red
        exit 1
    }
    $hostsFile = "$env:SystemRoot\System32\drivers\etc\hosts"
    $lines = Get-Content $hostsFile
    $kept = @(Remove-CqgHostsEntries -Lines $lines)
    if ($DryRun) {
        Write-Host "[DryRun] Would remove CQG hosts entries from $hostsFile"
    } else {
        $kept -join "`r`n" | Set-Content -Path $hostsFile -Encoding ASCII
        Write-Host "[+] CQG hosts entries removed."
    }
}

if ($DryRun) {
    Write-Host "[DryRun] REPO        : $REPO"
    Write-Host "[DryRun] Would start : $bridgeExe direct (working dir $bridgeDir)"
    Write-Host "[DryRun] Then start  : $coreExe (working dir $appDir)"
    foreach ($f in @($coreExe, $bridgeExe)) {
        $state = if (Test-Path $f) { "OK" } else { "MISSING" }
        Write-Host ("[DryRun] {0} : {1}" -f $state, $f)
    }
    exit 0
}

if (-not (Test-Path $coreExe)) {
    Write-Host "[ERROR] Core not found: $coreExe" -ForegroundColor Red
    exit 1
}
if (-not (Test-Path $bridgeExe)) {
    Write-Host "[ERROR] Bridge not found: $bridgeExe" -ForegroundColor Red
    exit 1
}

# -- warn (do not touch) about leftover CQG hosts entries -------------------
$hostsFile = "$env:SystemRoot\System32\drivers\etc\hosts"
$found = @()
foreach ($h in $cqgHosts) {
    if (Select-String -Path $hostsFile -Pattern ("127\.0\.0\.1\s+" + [regex]::Escape($h)) -Quiet -ErrorAction SilentlyContinue) {
        $found += $h
    }
}
if ($found.Count -gt 0) {
    Write-Host "[!] CQG hosts redirects still present (they do not affect Rithmic):" -ForegroundColor Yellow
    $found | ForEach-Object { Write-Host "    $_" -ForegroundColor Yellow }
    Write-Host "    In the Rithmic connection, uncheck 'Add backup hist. data' (UseVolServer)," -ForegroundColor Yellow
    Write-Host "    or run this script with -RestoreCqgHosts from an elevated PowerShell." -ForegroundColor Yellow
}

# -- start ----------------------------------------------------------------
Stop-DeepChartsProcesses

Write-Host "[+] Starting VolumetricaBridge directly (no CQG proxies) ..."
$bp = Start-Process -FilePath $bridgeExe -WorkingDirectory $bridgeDir -WindowStyle Hidden -PassThru
Write-Host "    VolumetricaBridge PID $($bp.Id)"
Start-Sleep -Seconds 3

Write-Host "[+] Starting Deepchart.Core ..."
$cp = Start-Process -FilePath $coreExe -WorkingDirectory $appDir -PassThru
Write-Host "    Deepchart.Core PID $($cp.Id)"

Write-Host ""
Write-Host "Rithmic mode started. In DeepChart:"
Write-Host "  1. Feed -> Feed Settings -> Add Connection -> Feed Source: Rithmic (Rithmic RAPI where offered)"
Write-Host "  2. Username / Password = Rithmic credentials (NOT your prop-firm dashboard login)"
Write-Host "  3. Gateway = the Server/Gateway matching the account, e.g."
Write-Host "       Rithmic Paper Trading Chicago  (paper account)"
Write-Host "       Rithmic Test Orangeburg        (Rithmic test account)"
Write-Host "  4. Advanced: leave 'Use RTrader Pro' OFF for direct RAPI; uncheck"
Write-Host "       'Add backup hist. data' (UseVolServer) if CQG hosts redirects remain"
Write-Host "  5. Save, then open the Feed dropdown and click the connection; Options -> Symbol Manage -> bind exchanges."
Write-Host ""
Write-Host "Full steps / troubleshooting: docs\RITHMIC_SETUP.md"
