# validate-config.ps1 — Config Validator for DeepCharts Portable
# Layer 1: Prevents config issues before they cause problems
# Run before DeepCharts starts to validate and auto-fix all configs

param(
    [switch]$Fix,           # Auto-fix issues (default: true)
    [switch]$DryRun         # Show what would be fixed without changing anything
)

$ErrorActionPreference = "Continue"
$rootDir = Split-Path -Parent $PSScriptRoot
$logDir = Join-Path $rootDir "logs"
if (-not (Test-Path $logDir)) { New-Item -ItemType Directory -Path $logDir -Force | Out-Null }
$logFile = Join-Path $logDir "validate.log"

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
    param([string]$Check, [string]$Detail, [string]$FixAction = "")
    $script:issues += @{ Check = $Check; Detail = $Detail; Fix = $FixAction }
    Log "FAIL: $Check — $Detail" "ERROR"
}

function Add-Fix {
    param([string]$Check, [string]$Detail)
    $script:fixes += @{ Check = $Check; Detail = $Detail }
    Log "FIXED: $Check — $Detail" "FIX"
}

Write-Host "`n========================================" -ForegroundColor Cyan
Write-Host " DeepCharts Config Validator" -ForegroundColor Cyan
Write-Host "========================================`n" -ForegroundColor Cyan
Log "Starting config validation"

# ============================================
# CHECK 1: Core Config
# ============================================
Write-Host "[1/7] Checking Core config..." -ForegroundColor White
$coreConfigPath = Join-Path $rootDir "app\Deepchart.Core.exe.config"
if (Test-Path $coreConfigPath) {
    $coreCfg = Get-Content $coreConfigPath -Raw

    # Required settings that Core MUST have
    $requiredCoreSettings = @(
        @{ Name = "bypassTrustedAppStrongNames"; Pattern = 'bypassTrustedAppStrongNames\s+enabled\s*=\s*"true"'; Fix = '<bypassTrustedAppStrongNames enabled="true"/>' },
        @{ Name = "legacyUnhandledExceptionPolicy"; Pattern = 'legacyUnhandledExceptionPolicy\s+enabled\s*=\s*"1"'; Fix = '<legacyUnhandledExceptionPolicy enabled="1"/>' },
        @{ Name = "generatePublisherEvidence"; Pattern = 'generatePublisherEvidence\s+enabled\s*=\s*"false"'; Fix = '<generatePublisherEvidence enabled="false"/>' },
        @{ Name = "xmlSerializerUseReflection"; Pattern = 'xmlSerializerUseReflection\s+enabled\s*=\s*"true"'; Fix = '<xmlSerializerUseReflection enabled="true"/>' }
    )

    foreach ($setting in $requiredCoreSettings) {
        if ($coreCfg -notmatch $setting.Pattern) {
            Add-Issue "Core config missing $($setting.Name)" "Core needs this setting to aggregate ticks into candles" "Inject into <runtime>"
            if (-not $DryRun) {
                $coreCfg = $coreCfg.Replace('<runtime>', "<runtime>`n    $($setting.Fix)")
                Add-Fix "Core config $($setting.Name)" "Added to <runtime> section"
            }
        }
    }

    # Check binding redirects
    if ($coreCfg -notmatch 'System\.Runtime\.CompilerServices\.Unsafe.*bindingRedirect') {
        Add-Issue "Core config missing Unsafe binding redirect" "Core needs this to load assemblies correctly" "Inject binding redirect"
        if (-not $DryRun) {
            $unsafeRedirect = @"
        <dependentAssembly>
            <assemblyIdentity name="System.Runtime.CompilerServices.Unsafe" publicKeyToken="b03f5f7f11d50a3a" culture="neutral" />
            <bindingRedirect oldVersion="0.0.0.0-6.0.0.0" newVersion="6.0.0.0" />
        </dependentAssembly>
"@
            $coreCfg = $coreCfg.Replace('</assemblyBinding>', "$unsafeRedirect`n        </assemblyBinding>")
            Add-Fix "Core config Unsafe binding redirect" "Added to <assemblyBinding>"
        }
    }

    if ($coreCfg -notmatch 'mscorlib\.XmlSerializers.*bindingRedirect') {
        Add-Issue "Core config missing XmlSerializers binding redirect" "Core needs this for XML serialization" "Inject binding redirect"
        if (-not $DryRun) {
            $xmlRedirect = @"
        <dependentAssembly>
            <assemblyIdentity name="mscorlib.XmlSerializers" publicKeyToken="b77a5c561934e089" culture="neutral" />
            <bindingRedirect oldVersion="0.0.0.0-4.0.0.0" newVersion="4.0.0.0" />
        </dependentAssembly>
"@
            $coreCfg = $coreCfg.Replace('</assemblyBinding>', "$xmlRedirect`n        </assemblyBinding>")
            Add-Fix "Core config XmlSerializers binding redirect" "Added to <assemblyBinding>"
        }
    }

    # Check system.web section
    if ($coreCfg -notmatch '<system\.web>') {
        Add-Issue "Core config missing system.web section" "Core needs this for client-side auth providers" "Inject system.web section"
        if (-not $DryRun) {
            $systemWeb = @"
  <system.web>
    <membership defaultProvider="ClientAuthenticationMembershipProvider">
      <providers>
        <add name="ClientAuthenticationMembershipProvider" type="System.Web.ClientServices.Providers.ClientFormsAuthenticationMembershipProvider, System.Web.Extensions, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" serviceUri="" />
      </providers>
    </membership>
    <roleManager defaultProvider="ClientRoleProvider" enabled="true">
      <providers>
        <add name="ClientRoleProvider" type="System.Web.ClientServices.Providers.ClientRoleProvider, System.Web.Extensions, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" serviceUri="" cacheTimeout="86400" />
      </providers>
    </roleManager>
  </system.web>
"@
            $coreCfg = $coreCfg.Replace('</configuration>', "$systemWeb`n</configuration>")
            Add-Fix "Core config system.web section" "Added membership and roleManager providers"
        }
    }

    # Save if changed
    if (-not $DryRun -and $fixes.Count -gt 0) {
        Set-Content -Path $coreConfigPath -Value $coreCfg -Encoding UTF8 -Force
        Log "Core config saved with fixes" "FIX"
    }
} else {
    Add-Issue "Core config not found" "$coreConfigPath does not exist" "Cannot fix — file missing"
}

# ============================================
# CHECK 2: Bridge Config (must NOT have forbidden settings)
# ============================================
Write-Host "[2/7] Checking Bridge config..." -ForegroundColor White
$bridgeConfigPath = Join-Path $rootDir "app\bridge\VolumetricaBridge.exe.config"
if (Test-Path $bridgeConfigPath) {
    $bridgeCfg = Get-Content $bridgeConfigPath -Raw

    # Settings that BREAK Bridge — must NOT be present
    $forbiddenBridgeSettings = @(
        @{ Name = "bypassTrustedAppStrongNames"; Pattern = 'bypassTrustedAppStrongNames' },
        @{ Name = "legacyUnhandledExceptionPolicy"; Pattern = 'legacyUnhandledExceptionPolicy' },
        @{ Name = "generatePublisherEvidence"; Pattern = 'generatePublisherEvidence' }
    )

    foreach ($setting in $forbiddenBridgeSettings) {
        if ($bridgeCfg -match $setting.Pattern) {
            Add-Issue "Bridge config has forbidden setting: $($setting.Name)" "This causes Bridge to silently hang" "Remove from config"
            if (-not $DryRun) {
                # Remove the line containing the forbidden setting
                $bridgeCfg = $bridgeCfg -replace "(?m)\s*<$($setting.Name)[^/]*/>\s*\r?\n", "`n"
                $bridgeCfg = $bridgeCfg -replace "(?m)\s*<$($setting.Name)[^>]*>.*?</$($setting.Name)>\s*\r?\n", "`n"
                Add-Fix "Bridge config $($setting.Name)" "Removed forbidden setting"
            }
        }
    }

    # Save if changed
    if (-not $DryRun -and $fixes.Count -gt 0) {
        Set-Content -Path $bridgeConfigPath -Value $bridgeCfg -Encoding UTF8 -Force
        Log "Bridge config saved with fixes" "FIX"
    }
} else {
    Add-Issue "Bridge config not found" "$bridgeConfigPath does not exist" "Cannot fix — file missing"
}

# ============================================
# CHECK 3: Python Version
# ============================================
Write-Host "[3/7] Checking Python version..." -ForegroundColor White
$pythonPathFile = Join-Path $rootDir ".python_path"
if (Test-Path $pythonPathFile) {
    $pythonPath = Get-Content $pythonPathFile -Raw
    if ($pythonPath -match "3\.14" -or $pythonPath -match "3\.13") {
        Add-Issue "Python version is $($pythonPath -replace '.*python','python')" "Python 3.13/3.14 breaks TLS 1.2" "Switch to Python 3.11"
        if (-not $DryRun) {
            # Find Python 3.11
            $py311 = $null
            $searchPaths = @(
                "$env:LOCALAPPDATA\Programs\Python\Python311\python.exe",
                "C:\Python311\python.exe",
                "$env:LOCALAPPDATA\Programs\Python\Python311-32\python.exe",
                "$env:LOCALAPPDATA\Programs\Python\Python311-64\python.exe"
            )
            foreach ($p in $searchPaths) {
                if (Test-Path $p) { $py311 = $p; break }
            }
            if (-not $py311) {
                $py311 = (Get-Command python3.11 -ErrorAction SilentlyContinue).Source
            }
            if ($py311) {
                Set-Content -Path $pythonPathFile -Value $py311 -NoNewline -Force
                Add-Fix "Python version" "Switched to $py311"
            } else {
                Add-Issue "Python 3.11 not found" "Cannot auto-fix — install Python 3.11" ""
            }
        }
    } else {
        Log "Python version OK: $pythonPath" "INFO"
    }
} else {
    Add-Issue ".python_path file not found" "$pythonPathFile does not exist" "Cannot check Python version"
}

# ============================================
# CHECK 4: Hosts File
# ============================================
Write-Host "[4/7] Checking hosts file..." -ForegroundColor White
$hostsFile = "$env:SystemRoot\System32\drivers\etc\hosts"
$hostsContent = Get-Content $hostsFile -Raw
$requiredHosts = @("demoapi.cqg.com", "api.cqg.com")

foreach ($host in $requiredHosts) {
    if ($hostsContent -notmatch "127\.0\.0\.1\s+$host") {
        Add-Issue "Hosts file missing $host" "CQG traffic won't go through proxy" "Add hosts entry"
        if (-not $DryRun) {
            Add-Content -Path $hostsFile -Value "`n127.0.0.1 $host" -Force
            Add-Fix "Hosts file" "Added 127.0.0.1 $host"
        }
    }
}

# ============================================
# CHECK 5: Stub DLLs
# ============================================
Write-Host "[5/7] Checking stub DLLs..." -ForegroundColor White
$stubPaths = @(
    @{ Path = "app\mscorlib.XmlSerializers.dll"; Name = "Core stub" },
    @{ Path = "app\bridge\mscorlib.XmlSerializers.dll"; Name = "Bridge stub" }
)

foreach ($stub in $stubPaths) {
    $fullPath = Join-Path $rootDir $stub.Path
    if (-not (Test-Path $fullPath)) {
        Add-Issue "$($stub.Name) missing" "$fullPath does not exist" "Cannot auto-fix — regenerate with ilasm"
    } else {
        $size = (Get-Item $fullPath).Length
        if ($size -lt 1000) {
            Add-Issue "$($stub.Name) too small" "File is $size bytes, expected ~1536" "May need regeneration"
        }
    }
}

# ============================================
# CHECK 6: CA Certs
# ============================================
Write-Host "[6/7] Checking CA certificates..." -ForegroundColor White
$certPaths = @(
    @{ Path = "certs\mitm_ca\cert.pem"; Name = "TLS cert" },
    @{ Path = "certs\mitm_ca\ca.pem"; Name = "CA cert" },
    @{ Path = "certs\mitm_ca\ca.key"; Name = "CA key" }
)

foreach ($cert in $certPaths) {
    $fullPath = Join-Path $rootDir $cert.Path
    if (-not (Test-Path $fullPath)) {
        Add-Issue "$($cert.Name) missing" "$fullPath does not exist" "Cannot auto-fix — regenerate certs"
    }
}

# ============================================
# CHECK 7: Launcher
# ============================================
Write-Host "[7/7] Checking launcher..." -ForegroundColor White
$launcherPath = Join-Path $rootDir "Deepchart.exe"
if (-not (Test-Path $launcherPath)) {
    Add-Issue "Launcher not found" "$launcherPath does not exist" "Cannot auto-fix — recompile from launcher/"
} else {
    $launcherExe = Get-Item $launcherPath
    $age = (Get-Date) - $launcherExe.LastWriteTime
    if ($age.TotalDays -gt 30) {
        Log "Launcher is $([math]::Round($age.TotalDays)) days old — consider recompiling" "WARN"
    }
}

# ============================================
# Summary
# ============================================
Write-Host "`n========================================" -ForegroundColor Cyan
Write-Host " Validation Summary" -ForegroundColor Cyan
Write-Host "========================================`n" -ForegroundColor Cyan

if ($issues.Count -eq 0) {
    Write-Host "ALL CHECKS PASSED" -ForegroundColor Green
    Log "All checks passed" "INFO"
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
    if ($DryRun) {
        Write-Host "`nDRY RUN — no changes were made. Run without -DryRun to apply fixes." -ForegroundColor Yellow
    }
}

Write-Host "`nLog saved to: $logFile" -ForegroundColor Gray
Log "Validation complete: $($issues.Count) issues, $($fixes.Count) fixes" "INFO"

if ($issues.Count -gt 0 -and $fixes.Count -lt $issues.Count) {
    exit 1
} else {
    exit 0
}
