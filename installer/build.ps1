<#
.SYNOPSIS
    Build DeepCharts Portable installer (.exe)
.DESCRIPTION
    Builds launcher + proxy, stages payload, compiles Inno Setup, optionally signs.
#>

param(
    [string]$RepoRoot = (Split-Path -Parent $PSScriptRoot),
    [string]$Version = "1.0.0",
    [switch]$Sign,
    [string]$CertPath,
    [string]$CertPassword,
    [string]$TimestampUrl = "http://timestamp.sectigo.com"
)

$ErrorActionPreference = "Stop"
$scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$payloadDir = Join-Path $scriptRoot "payload"
$issFile = Join-Path $scriptRoot "DeepCharts.iss"
$outputDir = Join-Path (Split-Path -Parent $scriptRoot) "output"
$iscc = "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"

Write-Host "============================================" -ForegroundColor Cyan
Write-Host "  DeepCharts Portable Installer Build" -ForegroundColor Cyan
Write-Host "============================================" -ForegroundColor Cyan

# ─── 1. Build Launcher ──────────────────────────────────────────────────────────
Write-Host "[1/6] Building DeepChartsLauncher.exe (dotnet)..." -ForegroundColor White
$launcherProj = Join-Path $RepoRoot "src" "Launcher" "DeepChartsLauncher.csproj"
dotnet publish "$launcherProj" -c Release -o "$payloadDir" --self-contained false 2>&1 | Out-Null
$launcherExe = Join-Path $payloadDir "DeepChartsLauncher.exe"
if (-not (Test-Path $launcherExe)) { throw "Launcher build failed" }
Write-Host "  [+] DeepChartsLauncher.exe built: $((Get-Item $launcherExe).Length) bytes" -ForegroundColor Green

# ─── 2. Build Proxy ──────────────────────────────────────────────────────────────
Write-Host "[2/6] Building DeepChartsProxy (PyInstaller)..." -ForegroundColor White
$proxyBuild = Join-Path $RepoRoot "src" "proxy" "build_proxy.ps1"
& "$proxyBuild" -SkipInstall
$proxyDir = Join-Path $RepoRoot "src" "proxy" "dist" "DeepChartsProxy"
$proxyPayloadDir = Join-Path $payloadDir "proxy"
if (Test-Path $proxyPayloadDir) { Remove-Item $proxyPayloadDir -Recurse -Force }
Copy-Item $proxyDir $proxyPayloadDir -Recurse -Force
Write-Host "  [+] DeepChartsProxy staged ($((Get-ChildItem $proxyPayloadDir -Recurse | Measure-Object Length -Sum).Sum / 1MB) MB)" -ForegroundColor Green

# ─── 3. Clean payload directories ──────────────────────────────────────────────
# NOTE: Staging is by explicit allowlist only. scripts/ is intentionally excluded
# from the installer payload. No wildcard-copy of the repo root.
Write-Host "[3/6] Staging payload files..." -ForegroundColor White
New-Item -ItemType Directory -Path (Join-Path $payloadDir "app") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $payloadDir "certs") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $payloadDir "userdata") -Force | Out-Null

# ─── 4. Stage app/ (Core + Bridge + DLLs) ───────────────────────────────────────
$appSrc = Join-Path $RepoRoot "app"
$appDst = Join-Path $payloadDir "app"
Copy-Item (Join-Path $appSrc "*") $appDst -Recurse -Force -Exclude @("*.pdb", "*.xml", "*.config.backup")

# Ensure bridge config has xmlSerializerUseReflection
$bridgeCfg = Join-Path $appDst "bridge\VolumetricaBridge.exe.config"
if (Test-Path $bridgeCfg) {
    $cfg = Get-Content $bridgeCfg -Raw
    if ($cfg -notmatch "xmlSerializerUseReflection") {
        $cfg = $cfg.Replace('</runtime>', '        <xmlSerializerUseReflection enabled="true"/>' + "`n" + '    </runtime>')
        Set-Content -Path $bridgeCfg -Value $cfg -Encoding UTF8 -Force
    }
}

# ─── 5. Stage certs & userdata ──────────────────────────────────────────────────
$certsSrc = Join-Path $RepoRoot "certs\mitm_ca"
$certsDst = Join-Path $payloadDir "certs\mitm_ca"
if (Test-Path $certsSrc) {
    Copy-Item (Join-Path $certsSrc "*") $certsDst -Force -Exclude @("cert.pem", "key.pem")
}

$userdataSrc = Join-Path $RepoRoot "userdata"
$userdataDst = Join-Path $payloadDir "userdata"
if (Test-Path $userdataSrc) {
    Copy-Item (Join-Path $userdataSrc "*") $userdataDst -Recurse -Force
}

# ─── 6. Remove built-in launchers from app/ (we ship our own) ───────────────────
@("Deepchart.exe", "BridgeWrapper.exe") | ForEach-Object {
    $old = Join-Path $appDst $_
    if (Test-Path $old) { Remove-Item $old -Force }
}

# ============================================
# COMPILE INNO SETUP
# ============================================
Write-Host "[4/6] Compiling Inno Setup installer..." -ForegroundColor White
New-Item -ItemType Directory -Path $outputDir -Force | Out-Null

$isccArgs = @(
    "/Qp",
    "/O$outputDir",
    "/FDeepCharts-Setup-$Version",
    "/DAppVersion=$Version",
    $issFile
)
$exitCode = & $iscc $isccArgs
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed (exit code: $LASTEXITCODE)" }

$setupExe = Get-ChildItem $outputDir -Filter "DeepCharts-Setup-$Version.exe" | Select-Object -First 1
if (-not $setupExe) { throw "Installer not found in output directory" }
Write-Host "  [+] Installer: $($setupExe.FullName) ($([math]::Round($setupExe.Length/1MB,1)) MB)" -ForegroundColor Green

# ============================================
# SIGN (OPTIONAL)
# ============================================
if ($Sign -and $CertPath) {
    Write-Host "[5/6] Signing installer..." -ForegroundColor White
    if (-not (Test-Path $CertPath)) { throw "Certificate not found: $CertPath" }
    & signtool sign /f $CertPath /p $CertPassword /tr $TimestampUrl /td sha256 /fd sha256 $setupExe.FullName
    if ($LASTEXITCODE -eq 0) {
        Write-Host "  [+] Signed successfully" -ForegroundColor Green
    } else { throw "Signing failed" }
}

# ============================================
# SIGN LAUNCHER (OPTIONAL)
# ============================================
if ($Sign -and $CertPath) {
    Write-Host "[6/6] Signing launcher..." -ForegroundColor White
    & signtool sign /f $CertPath /p $CertPassword /tr $TimestampUrl /td sha256 /fd sha256 $launcherExe
    if ($LASTEXITCODE -eq 0) {
        Write-Host "  [+] Launcher signed" -ForegroundColor Green
    }
}

Write-Host "`n============================================" -ForegroundColor Cyan
Write-Host "  BUILD COMPLETE" -ForegroundColor Cyan
Write-Host "============================================" -ForegroundColor Cyan
Write-Host "Launcher: $launcherExe" -ForegroundColor White
Write-Host "Proxy:    $proxyPayloadDir\DeepChartsProxy.exe ($((Get-ChildItem $proxyPayloadDir -Recurse | Measure-Object Length -Sum).Sum / 1MB) MB)" -ForegroundColor White
Write-Host "Setup:    $($setupExe.FullName) ($([math]::Round($setupExe.Length/1MB,1)) MB)" -ForegroundColor White
Write-Host "Version:  $Version" -ForegroundColor White
