# Unit tests for the Rithmic mode launcher.
# No Pester dependency, no admin, no network, no processes started.
# Run:  powershell -NoProfile -ExecutionPolicy Bypass -File tests\test-rithmic-mode.ps1

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
$script = Join-Path $repo "scripts\start-deepcharts-rithmic.ps1"
$module = Join-Path $repo "scripts\RithmicModeHelpers.psm1"
$docs   = Join-Path $repo "docs\RITHMIC_SETUP.md"
$readme = Join-Path $repo "README.md"

$pass = 0
$fail = 0
$failures = New-Object System.Collections.Generic.List[string]

function Assert-True {
    param([bool]$Condition, [string]$Name)
    if ($Condition) {
        $script:pass++
        Write-Host "  [PASS] $Name"
    } else {
        $script:fail++
        $script:failures.Add($Name)
        Write-Host "  [FAIL] $Name" -ForegroundColor Red
    }
}

Write-Host "== Rithmic mode unit tests =="

# 1. Launcher script parses cleanly
$tokens = $null
$errors = $null
[System.Management.Automation.Language.Parser]::ParseFile($script, [ref]$tokens, [ref]$errors) | Out-Null
Assert-True ($errors.Count -eq 0) "start-deepcharts-rithmic.ps1 parses without errors"
if ($errors.Count -gt 0) {
    $errors | ForEach-Object { Write-Host "    $($_.Message)" }
}

# 2. Helper module: domain list is the exact 4 CQG/historical domains
Import-Module $module -Force
$domains = @(Get-CqgHostDomains)
Assert-True ($domains.Count -eq 4) "CQG host list has 4 domains"
Assert-True ($domains -contains "demoapi.cqg.com") "host list contains demoapi.cqg.com"
Assert-True ($domains -contains "api.cqg.com") "host list contains api.cqg.com"
Assert-True ($domains -contains "depth-it.historical.deepcharts.com") "host list contains depth-it.historical.deepcharts.com"
Assert-True ($domains -contains "data-b.historical.deepcharts.com") "host list contains data-b.historical.deepcharts.com"

# 3. Test-CqgHostsLine matches exactly the redirect lines, not lookalikes
Assert-True (Test-CqgHostsLine "127.0.0.1 demoapi.cqg.com") "matches 127.0.0.1 demoapi.cqg.com"
Assert-True (Test-CqgHostsLine "127.0.0.1 api.cqg.com") "matches 127.0.0.1 api.cqg.com"
Assert-True (Test-CqgHostsLine "127.0.0.1 api.cqg.com # comment") "matches line with trailing comment"
Assert-True (Test-CqgHostsLine "`t127.0.0.1`tdepth-it.historical.deepcharts.com") "matches tab-separated line"
Assert-True (-not (Test-CqgHostsLine "127.0.0.1 api.cqg.com.example.com")) "does not match lookalike domain"
Assert-True (-not (Test-CqgHostsLine "127.0.0.1 historical.deepcharts.com")) "does not match other deepcharts domain"
Assert-True (-not (Test-CqgHostsLine "10.0.0.1 other.example.com")) "does not match unrelated line"
Assert-True (-not (Test-CqgHostsLine "")) "does not match empty line"

# 4. Remove-CqgHostsEntries removes only the 4 entries, keeps everything else
$inputLines = @(
    "127.0.0.1 localhost",
    "127.0.0.1 demoapi.cqg.com",
    "127.0.0.1 api.cqg.com",
    "127.0.0.1 depth-it.historical.deepcharts.com",
    "127.0.0.1 data-b.historical.deepcharts.com",
    "10.0.0.1 api.cqg.com.example.com",
    "127.0.0.1 other.example.com",
    ""
)
$kept = @(Remove-CqgHostsEntries -Lines $inputLines)
Assert-True ($kept.Count -eq 4) "removes exactly 4 entries (keeps 4 lines)"
Assert-True ($kept -contains "127.0.0.1 localhost") "keeps localhost"
Assert-True ($kept -contains "10.0.0.1 api.cqg.com.example.com") "keeps lookalike line"
Assert-True ($kept -contains "127.0.0.1 other.example.com") "keeps unrelated host"
Assert-True (-not ($kept -match "127\.0\.0\.1\s+(demoapi\.cqg\.com|api\.cqg\.com|depth-it\.historical\.deepcharts\.com|data-b\.historical\.deepcharts\.com)\s*$")) "no CQG redirect lines remain"

# 4b. Command-line detection used to stop leftover CQG proxy processes
$proxyCmd1 = '"C:\Python311\python.exe" "C:\repo\proxy\mitm\bridge_mitm_proxy.py"'
$proxyCmd2 = 'python.exe C:\repo\proxy\mitm\vol_hist_server.py'
Assert-True (Test-CqgProxyCommandLine -CommandLine $proxyCmd1) "matches quoted bridge_mitm_proxy.py command line"
Assert-True (Test-CqgProxyCommandLine -CommandLine $proxyCmd2) "matches unquoted vol_hist_server.py command line"
Assert-True (-not (Test-CqgProxyCommandLine -CommandLine 'python.exe C:\repo\other.py')) "does not match unrelated python command line"
Assert-True (-not (Test-CqgProxyCommandLine -CommandLine '')) "does not match empty command line"
Assert-True (-not (Test-CqgProxyCommandLine -CommandLine $null)) "does not match null command line"

# 5. Static checks: Rithmic mode must not start CQG MITM / mock / firewall
$scriptText = Get-Content $script -Raw
$startsProxy = $scriptText -match 'Start-Process[^\r\n]*(bridge_mitm_proxy|vol_hist_server|DeepChartsProxy|DeepChartsHistServer)'
Assert-True (-not $startsProxy) "does not Start-Process the CQG proxy or mock hist server"
$usesWrapper = $scriptText -match 'Start-Process[^\r\n]*BridgeWrapper'
Assert-True (-not $usesWrapper) "does not Start-Process the packaged BridgeWrapper (legacy CQG launcher)"
$stopsProxy = ($scriptText -match 'Get-CimInstance\s+Win32_Process') -and ($scriptText -match 'Test-CqgProxyCommandLine')
Assert-True $stopsProxy "stops leftover CQG proxy Python processes by command line"
$newFirewall = $scriptText -match 'New-NetFirewallRule|netsh\s+advfirewall'
Assert-True (-not $newFirewall) "does not touch firewall rules"
$certCmd = $scriptText -match 'Import-Certificate|Cert:\\LocalMachine|New-SelfSignedCertificate'
Assert-True (-not $certCmd) "does not install a CA certificate"

# 6. DryRun child process: exit 0 + expected plan lines (script uses exit, so spawn a process)
$outFile = [System.IO.Path]::GetTempFileName()
$errFile = [System.IO.Path]::GetTempFileName()
$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = "powershell.exe"
$psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$script`" -DryRun"
$psi.UseShellExecute = $false
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$psi.CreateNoWindow = $true
$p = [System.Diagnostics.Process]::Start($psi)
$out = $p.StandardOutput.ReadToEnd()
$err = $p.StandardError.ReadToEnd()
$p.WaitForExit()
$exit = $p.ExitCode
Assert-True ($exit -eq 0) "DryRun exits 0 (got $exit)"
Assert-True ($out -match '\[DryRun\] Would start : .*VolumetricaBridge\.exe direct') "DryRun starts VolumetricaBridge directly"
Assert-True (-not ($out -match 'BridgeWrapper|--wait')) "DryRun does not use the legacy BridgeWrapper --wait path"
Assert-True ($out -match '\[DryRun\] Then start\s+: .*Deepchart\.Core\.exe') "DryRun mentions Deepchart.Core.exe"
Assert-True ($out -match '\[DryRun\] OK : .*Deepchart\.Core\.exe') "DryRun says Core exists"
Assert-True ($out -match '\[DryRun\] OK : .*VolumetricaBridge\.exe') "DryRun says Bridge exists"
Assert-True (-not ($out -match 'WARNING|FAIL')) "DryRun has no failure lines"
Remove-Item $outFile,$errFile -Force -ErrorAction SilentlyContinue

# 7. Docs present and README links them
Assert-True (Test-Path $docs) "docs/RITHMIC_SETUP.md exists"
$readmeText = Get-Content $readme -Raw
Assert-True ($readmeText -match 'Rithmic Mode') "README has Rithmic Mode section"
Assert-True ($readmeText -match 'start-deepcharts-rithmic\.ps1') "README references the Rithmic launcher"
Assert-True ($readmeText -match 'docs/RITHMIC_SETUP\.md') "README links the setup doc"

Write-Host ""
Write-Host "== Result: $pass passed, $fail failed =="
if ($fail -gt 0) {
    $failures | ForEach-Object { Write-Host "  failed: $_" -ForegroundColor Red }
    exit 1
}
exit 0
