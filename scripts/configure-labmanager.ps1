<#
.SYNOPSIS
Configures the published UpdateAgent LabManager for a pilot.

.DESCRIPTION
Writes the listen URL into publish\labmanager\appsettings.json.
Run this before starting the LabManager. The app has no token authentication.

.EXAMPLE
.\scripts\configure-labmanager.ps1

.EXAMPLE
.\scripts\configure-labmanager.ps1 -ListenUrl "http://0.0.0.0:5080"

.PARAMETER ListenUrl
Absolute http/https bind URL using TCP port 5080. The teacher PC firewall only
opens TCP 5080 on Domain and Private profiles; other ports are rejected.
#>
[CmdletBinding()]
param(
    [string]$PublishDir,
    [string]$ListenUrl = "http://0.0.0.0:5080"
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
if ($uri.Port -ne 5080) {
    throw 'ListenUrl must use TCP port 5080; the teacher firewall only opens TCP 5080.'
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
Write-Host "The dashboard is served at $ListenUrl (open http://<teacher-ip>:5080 from a browser)."
