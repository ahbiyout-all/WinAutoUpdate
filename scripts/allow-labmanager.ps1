<#
.SYNOPSIS
Opens or removes the Windows Firewall rules for the LabManager on the teacher PC.

.DESCRIPTION
Creates the default and version-appended rules with the same group and names as
the LabManager installer: "UpdateAgent LabManager" and
"UpdateAgent LabManager <version>". Inbound TCP is allowed from Private and
Domain networks; Public networks stay blocked. The port comes from the installed
or published appsettings.json (Urls/ListenUrl) when available, otherwise 5080.
Run on the teacher PC as administrator.

.EXAMPLE
.\scripts\allow-labmanager.ps1

.EXAMPLE
.\scripts\allow-labmanager.ps1 -Port 5080 -ProductVersion <version>

.EXAMPLE
# Classroom B server on TCP 5081 when several LabManagers share one subnet:
.\scripts\allow-labmanager.ps1 -PortPreset class-b -ProductVersion <version>

.EXAMPLE
.\scripts\allow-labmanager.ps1 -Remove
#>
[CmdletBinding()]
param(
    [int]$Port = 5080,
    [ValidateSet('class-a', 'class-b', 'class-c', 'class-d', 'class-e')]
    [string]$PortPreset,
    [string]$ProductVersion,
    [string]$RuleGroup = "UpdateAgent LabManager",
    [switch]$Remove
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot

function Assert-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw "This script must run from an elevated PowerShell (Run as administrator)."
    }
}

function Get-LabManagerPortPresetPort {
    param([Parameter(Mandatory = $true)][string]$Preset)

    switch ($Preset) {
        'class-a' { return 5080 }
        'class-b' { return 5081 }
        'class-c' { return 5082 }
        'class-d' { return 5083 }
        'class-e' { return 5084 }
        default { throw "Unknown port preset: $Preset (class-a..class-e)" }
    }
}

function Get-ProductVersion {
    $propsPath = Join-Path $repoRoot "Directory.Build.props"
    $text = Get-Content -LiteralPath $propsPath -Raw
    if ($text -notmatch '<Version>\s*([^<]+?)\s*</Version>') {
        throw "No <Version> element found in $propsPath."
    }
    $raw = $Matches[1].Trim()
    if ($raw -notmatch '^\d+\.\d+\.\d+$') {
        throw "Version must look like Major.Minor.Build (digits only): $raw"
    }
    return $raw
}

function Get-ConfiguredLabManagerPort {
    $configPaths = @()
    foreach ($root in @(${env:ProgramFiles}, ${env:ProgramFiles(x86)})) {
        if ([string]::IsNullOrWhiteSpace($root)) { continue }
        $configPaths += (Join-Path $root "UpdateAgent\LabManager\appsettings.json")
    }
    $configPaths += (Join-Path $repoRoot "publish\labmanager\appsettings.json")

    foreach ($configPath in $configPaths) {
        if ([string]::IsNullOrWhiteSpace($configPath) -or -not (Test-Path -LiteralPath $configPath)) {
            continue
        }
        try {
            $config = Get-Content -LiteralPath $configPath -Raw -Encoding UTF8 | ConvertFrom-Json
        }
        catch {
            continue
        }

        foreach ($listenValue in @($config.Urls, $config.ListenUrl)) {
            if ([string]::IsNullOrWhiteSpace([string]$listenValue)) { continue }
            foreach ($entry in ([string]$listenValue -split '[;,\s]+')) {
                $match = [regex]::Match($entry, '^(?:https?://)?.*:(\d+)/?$')
                if (-not $match.Success) { continue }
                $parsed = 0
                if ([int]::TryParse($match.Groups[1].Value, [ref]$parsed) -and
                    $parsed -gt 0 -and $parsed -le 65535) {
                    return $parsed
                }
            }
        }
    }
    return 5080
}

Assert-Administrator

if (-not [string]::IsNullOrWhiteSpace($PortPreset)) {
    $presetPort = Get-LabManagerPortPresetPort -Preset $PortPreset
    if ($PSBoundParameters.ContainsKey('Port') -and $Port -ne $presetPort) {
        throw "-Port $Port does not match -PortPreset $PortPreset ($presetPort)."
    }
    $Port = $presetPort
}

# Only an explicit -Port overrides the configured value.
if ([string]::IsNullOrWhiteSpace($PortPreset) -and -not $PSBoundParameters.ContainsKey('Port')) {
    $Port = Get-ConfiguredLabManagerPort
}

if ($Port -lt 1025 -or $Port -gt 65535) {
    throw "Port must be between 1025 and 65535: $Port"
}

if ([string]::IsNullOrWhiteSpace($ProductVersion)) {
    $ProductVersion = Get-ProductVersion
}

$ruleNames = @(
    "UpdateAgent LabManager",
    "UpdateAgent LabManager $ProductVersion"
)

$existing = @()
foreach ($ruleName in $ruleNames) {
    $existing += @(Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue)
}
$existing += @(Get-NetFirewallRule -Group $RuleGroup -ErrorAction SilentlyContinue)
$existing = @($existing | Select-Object -Unique)

if ($existing.Count -gt 0) {
    Write-Host "Removing $($existing.Count) existing UpdateAgent LabManager firewall rule(s)."
    $existing | Remove-NetFirewallRule
}

if ($Remove) {
    Write-Host "Firewall rules removed." -ForegroundColor Green
    return
}

foreach ($ruleName in $ruleNames) {
    New-NetFirewallRule `
        -DisplayName $ruleName `
        -Group $RuleGroup `
        -Description "Allow student PCs to check in with the UpdateAgent LabManager." `
        -Direction Inbound `
        -Action Allow `
        -Protocol TCP `
        -LocalPort $Port `
        -Profile Private, Domain | Out-Null
}

Write-Host "Firewall rules created:" -ForegroundColor Green
$ruleNames | ForEach-Object { Write-Host "  $_ (TCP $Port, Private/Domain)" }
Write-Host "Verify with: Get-NetFirewallRule -Group `"$RuleGroup`""
