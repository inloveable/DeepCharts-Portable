# Helper functions for start-deepcharts-rithmic.ps1
# Dot-source / Import-Module to unit-test without starting the app.

$script:CqgHostDomains = @(
    "demoapi.cqg.com",
    "api.cqg.com",
    "depth-it.historical.deepcharts.com",
    "data-b.historical.deepcharts.com"
)

function Get-CqgHostDomains {
    return $script:CqgHostDomains
}

function Test-CqgHostsLine {
    [CmdletBinding()]
    param([AllowEmptyString()][string]$Line)
    foreach ($domain in $script:CqgHostDomains) {
        if ($Line -match ([regex]::Escape($domain) + '(\s|$)')) {
            return $true
        }
    }
    return $false
}

function Remove-CqgHostsEntries {
    [CmdletBinding()]
    param([AllowEmptyCollection()][string[]]$Lines)
    $kept = New-Object System.Collections.Generic.List[string]
    foreach ($line in $Lines) {
        if (-not (Test-CqgHostsLine -Line $line)) {
            [void]$kept.Add($line)
        }
    }
    return $kept.ToArray()
}

function Test-CqgProxyCommandLine {
    [CmdletBinding()]
    param([AllowNull()][AllowEmptyString()][string]$CommandLine)
    if ([string]::IsNullOrWhiteSpace($CommandLine)) { return $false }
    return [bool]($CommandLine -match '(?i)(?:^|[\\/])(bridge_mitm_proxy|vol_hist_server)\.py(?:\s|$|")')
}

Export-ModuleMember -Function Get-CqgHostDomains, Test-CqgHostsLine, Remove-CqgHostsEntries, Test-CqgProxyCommandLine
