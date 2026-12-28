<#
.SYNOPSIS
Configures the published UpdateAgent LabManager for a pilot.

.DESCRIPTION
Writes the listen URL into publish\labmanager\appsettings.json.
Run this before starting the LabManager. Admin token auth and HTTPS are optional
and disabled by default; existing AdminAuth/Https settings are preserved.

.EXAMPLE
.\scripts\configure-labmanager.ps1

.EXAMPLE
.\scripts\configure-labmanager.ps1 -ListenUrl "http://0.0.0.0:5080"

.PARAMETER ListenUrl
Absolute http/https bind URL. The port must be a lab preset port
(5080-5084, see -PortPreset) or a custom port in 1025-65535. The teacher PC
firewall must open the same port (allow-labmanager.ps1 / setup-labmanager-lab.ps1).

.PARAMETER PortPreset
Named classroom port preset: class-a (5080, default), class-b (5081),
class-c (5082), class-d (5083), class-e (5084). Use distinct presets when
several LabManager servers share one IP subnet. When -ListenUrl is not
supplied, only its port is changed to the preset port.
#>
[CmdletBinding()]
param(
    [string]$PublishDir,
    [string]$ListenUrl = "http://0.0.0.0:5080",
    [ValidateSet('class-a', 'class-b', 'class-c', 'class-d', 'class-e')]
    [string]$PortPreset
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($PublishDir)) {
    $PublishDir = Join-Path $repoRoot "publish\labmanager"
}
$PublishDir = [IO.Path]::GetFullPath($PublishDir)

function Set-JsonProperty {
    param($Object, [string]$Name, $Value)
    if ($null -eq $Object) { throw "Target JSON object is null." }
    if ($Object.PSObject.Properties.Name -contains $Name) {
        $Object.$Name = $Value
    }
    else {
        $Object | Add-Member -MemberType NoteProperty -Name $Name -Value $Value
    }
}

function Write-ConfigAtomic {
    param([string]$Path, $Object)

    $json = $Object | ConvertTo-Json -Depth 12
    $temp = "$Path.tmp"
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
    [IO.File]::WriteAllText($temp, $json, (New-Object System.Text.UTF8Encoding($false)))

    # Keep the app's own account able to read the installed configuration.
    $currentSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    & icacls $temp /inheritance:r /grant:r "*S-1-5-32-544:(F)" "*S-1-5-18:(R)" "*${currentSid}:(R)" | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue
        throw "Could not tighten the ACL on $temp. Configuration was not changed."
    }
    Move-Item -LiteralPath $temp -Destination $Path -Force
}

$configPath = Join-Path $PublishDir "appsettings.json"
if (-not (Test-Path -LiteralPath $configPath)) {
    throw "LabManager appsettings.json not found: $configPath. Run scripts\publish.ps1 first."
}

$uri = $null
if (-not [Uri]::TryCreate($ListenUrl, [UriKind]::Absolute, [ref]$uri) -or
    ($uri.Scheme -ne 'http' -and $uri.Scheme -ne 'https')) {
    throw 'ListenUrl must be an absolute http/https URL without credentials.'
}
if (-not [string]::IsNullOrEmpty($uri.UserInfo)) {
    throw 'ListenUrl must not contain userinfo (user:password@host).'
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

if (-not [string]::IsNullOrWhiteSpace($PortPreset)) {
    $presetPort = Get-LabManagerPortPresetPort -Preset $PortPreset
    if ($PSBoundParameters.ContainsKey('ListenUrl')) {
        if ($uri.Port -ne $presetPort) {
            throw "ListenUrl port $($uri.Port) does not match -PortPreset $PortPreset ($presetPort)."
        }
    }
    else {
        $ListenUrl = "$($uri.Scheme)://$($uri.Host):$presetPort"
        $uri = [Uri]$ListenUrl
    }
}

if ($uri.Port -lt 1025 -or $uri.Port -gt 65535) {
    throw "ListenUrl port must be 1025-65535 (presets class-a..class-e use 5080-5084): $($uri.Port)"
}

$config = Get-Content -LiteralPath $configPath -Raw -Encoding UTF8 | ConvertFrom-Json
$lab = $config.LabManager
if ($null -eq $lab) {
    $lab = [pscustomobject]@{}
    Set-JsonProperty -Object $config -Name "LabManager" -Value $lab
}

# Remove legacy token settings left in an older appsettings.json.
foreach ($legacy in @('AdminToken', 'AgentToken', 'AllowDefaultTokens', 'TokenRotation')) {
    if ($lab.PSObject.Properties.Name -contains $legacy) {
        $lab.PSObject.Properties.Remove($legacy)
    }
}
Set-JsonProperty $config "Urls" $ListenUrl

Write-ConfigAtomic -Path $configPath -Object $config

Write-Host "Updated $configPath" -ForegroundColor Green
Write-Host "  Urls = $ListenUrl"
Write-Host ""
Write-Host "Start the dashboard from its own folder so appsettings.json is picked up:"
Write-Host "  Set-Location `"$PublishDir`""
Write-Host "  .\UpdateAgent.LabManager.exe"
Write-Host ""
Write-Host "The dashboard is served at $ListenUrl (open http://<teacher-ip>:$($uri.Port) from a browser)."
