<#
.SYNOPSIS
    Build DeepCharts Portable installer (.exe)
.DESCRIPTION
    Stages payload from repo, compiles Inno Setup script, optionally signs output.
.NOTES
    Run from repo root or installer/ directory.
    Requires: Inno Setup 6, .NET Framework 4.8 (for csc.exe)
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
Write-Host "Repo:      $RepoRoot"
Write-Host "Payload:   $payloadDir"
Write-Host "Output:    $outputDir"
Write-Host "Version:   $Version"
Write-Host ""

# Clean payload
if (Test-Path $payloadDir) {
    Write-Host "[*] Cleaning payload directory..." -ForegroundColor Yellow
    Remove-Item $payloadDir -Recurse -Force -ErrorAction SilentlyContinue
}
New-Item -ItemType Directory -Path $payloadDir -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $payloadDir "app") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $payloadDir "proxy") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $payloadDir "scripts") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $payloadDir "certs") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $payloadDir "userdata") -Force | Out-Null

# ============================================
# STAGE PAYLOAD
# ============================================
Write-Host "`n[1/6] Staging app/ (Core + Bridge + DLLs)..." -ForegroundColor White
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

Write-Host "[2/6] Staging proxy/mitm (Python scripts)..." -ForegroundColor White
$proxySrc = Join-Path $RepoRoot "proxy\mitm"
$proxyDst = Join-Path $payloadDir "proxy\mitm"
Copy-Item (Join-Path $proxySrc "*") $proxyDst -Recurse -Force -Exclude @("__pycache__", "*.pyc", "*.log", "test_*.py", "tls_*.py")

Write-Host "[3/6] Staging scripts/ (validators, health, startup)..." -ForegroundColor White
$scriptsSrc = Join-Path $RepoRoot "scripts"
$scriptsDst = Join-Path $payloadDir "scripts"
Copy-Item (Join-Path $scriptsSrc "*") $scriptsDst -Recurse -Force -Exclude @("install.ps1", "build_launcher.ps1", "diagnose.ps1", "serializer.il", "start_all.ps1")
# Ensure startup.bat uses correct path
$startupBat = Join-Path $scriptsDst "startup.bat"
if (Test-Path $startupBat) {
    $content = Get-Content $startupBat -Raw
    $content = $content -replace 'scripts\\start-deepcharts\.ps1', 'scripts\start-deepcharts.ps1'
    Set-Content -Path $startupBat -Value $content -Encoding ASCII -Force
}

Write-Host "[4/6] Staging certs/ (CA templates)..." -ForegroundColor White
$certsSrc = Join-Path $RepoRoot "certs\mitm_ca"
$certsDst = Join-Path $payloadDir "certs\mitm_ca"
Copy-Item (Join-Path $certsSrc "*") $certsDst -Force -Exclude @("cert.pem", "key.pem") # Don't ship generated certs

Write-Host "[5/6] Staging userdata/ (chart templates)..." -ForegroundColor White
$userdataSrc = Join-Path $RepoRoot "userdata"
$userdataDst = Join-Path $payloadDir "userdata"
if (Test-Path $userdataSrc) {
    Copy-Item (Join-Path $userdataSrc "*") $userdataDst -Recurse -Force
}

Write-Host "[6/6] Building launchers (Deepchart.exe + BridgeWrapper.exe)..." -ForegroundColor White
# Build Deepchart.exe (launcher)
$launcherSrc = Join-Path $RepoRoot "launcher\Launcher.cs"
$launcherOut = Join-Path $payloadDir "Deepchart.exe"
$cscPaths = @(
    "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    "C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe"
)
$csc = $null
foreach ($p in $cscPaths) { if (Test-Path $p) { $csc = $p; break } }
if (-not $csc) { throw "csc.exe not found" }

$refs = @("System.Windows.Forms.dll", "System.dll", "System.Core.dll")
$args = @("/target:winexe", "/platform:anycpu", "/out:$launcherOut", "/nologo")
foreach ($r in $refs) { $args += "/reference:$r" }
$args += $launcherSrc
& $csc $args
if (-not (Test-Path $launcherOut)) { throw "Launcher build failed" }
Write-Host "  [+] Deepchart.exe built ($((Get-Item $launcherOut).Length) bytes)" -ForegroundColor Green

# Build BridgeWrapper.exe
$wrapperSrc = Join-Path $RepoRoot "launcher\BridgeWrapper.cs"
$wrapperOut = Join-Path $payloadDir "BridgeWrapper.exe"
$args = @("/target:exe", "/platform:x64", "/out:$wrapperOut", "/nologo")
$args += $wrapperSrc
& $csc $args
if (-not (Test-Path $wrapperOut)) { throw "BridgeWrapper build failed" }
Write-Host "  [+] BridgeWrapper.exe built ($((Get-Item $wrapperOut).Length) bytes)" -ForegroundColor Green

# ============================================
# COMPILE INNO SETUP
# ============================================
Write-Host "`n[2/2] Compiling Inno Setup installer..." -ForegroundColor White
New-Item -ItemType Directory -Path $outputDir -Force | Out-Null

$isccArgs = @(
    "/Qp",
    "/O$outputDir",
    "/FDeepCharts-Setup-$Version",
    "/DAppVersion=$Version",
    $issFile
)
$exitCode = & $iscc $isccArgs
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup compilation failed (exit code: $LASTEXITCODE)"
}

$setupExe = Get-ChildItem $outputDir -Filter "DeepCharts-Setup-$Version.exe" | Select-Object -First 1
if (-not $setupExe) {
    throw "Installer not found in output directory"
}
Write-Host "`n[+] Installer built: $($setupExe.FullName) ($([math]::Round($setupExe.Length/1MB,1)) MB)" -ForegroundColor Green

# ============================================
# SIGN (OPTIONAL)
# ============================================
if ($Sign -and $CertPath) {
    Write-Host "`n[3/3] Signing installer..." -ForegroundColor White
    if (-not (Test-Path $CertPath)) { throw "Certificate not found: $CertPath" }
    
    $signArgs = @(
        "sign",
        "/f", $CertPath,
        "/p", $CertPassword,
        "/tr", $TimestampUrl,
        "/td", "sha256",
        "/fd", "sha256",
        $setupExe.FullName
    )
    $signtool = Get-Command "signtool.exe" -ErrorAction SilentlyContinue
    if (-not $signtool) {
        # Try Windows SDK paths
        $sdkPaths = @(
            "C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe",
            "C:\Program Files (x86)\Windows Kits\10\bin\*\x86\signtool.exe"
        )
        foreach ($p in $sdkPaths) {
            $matches = Resolve-Path $p -ErrorAction SilentlyContinue
            if ($matches) { $signtool = $matches[0]; break }
        }
    }
    if (-not $signtool) { throw "signtool.exe not found (install Windows SDK)" }
    
    & $signtool.Source $signArgs
    if ($LASTEXITCODE -eq 0) {
        Write-Host "[+] Installer signed successfully" -ForegroundColor Green
    } else {
        throw "Signing failed"
    }
}

Write-Host "`n============================================" -ForegroundColor Cyan
Write-Host "  BUILD COMPLETE" -ForegroundColor Cyan
Write-Host "============================================" -ForegroundColor Cyan
Write-Host "Installer: $($setupExe.FullName)" -ForegroundColor White
Write-Host "Size:      $([math]::Round($setupExe.Length/1MB,1)) MB" -ForegroundColor White
Write-Host "Version:   $Version" -ForegroundColor White
