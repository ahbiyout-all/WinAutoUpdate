<#
.SYNOPSIS
Prepares the teacher PC to host the UpdateAgent LabManager for a lab deployment.

.DESCRIPTION
One-shot setup for the hub-and-spoke (~50 PCs) topology:
  1. Writes the listen URL into the installed or published appsettings.json.
     Optional admin token authentication (LabManager:AdminAuth:Token) and
     HTTPS (LabManager:Https) are off by default and preserved by this script.
     When HTTPS is enabled in appsettings.json, health checks and printed URLs
     use https:// on the same (or LabManager:Https:Port) port.
  2. Opens inbound TCP <Port> on Domain/Private network profiles only.
  3. Registers the headless API server as the UpdateAgentLabManager Windows service.
     Any legacy at-logon scheduled task is removed to avoid duplicate servers.
  4. Starts the service when needed and verifies GET /api/health.

Run on the teacher PC from an elevated PowerShell.

.EXAMPLE
.\scripts\setup-labmanager-lab.ps1

.EXAMPLE
.\scripts\setup-labmanager-lab.ps1 -ConfigPath "C:\Program Files\UpdateAgent\LabManager\appsettings.json" -Port 5080 -DryRun

.EXAMPLE
# Several LabManagers on one subnet: give this classroom its own preset port.
.\scripts\setup-labmanager-lab.ps1 -PortPreset class-b
#>
[CmdletBinding()]
param(
    [string]$ConfigPath,
    [int]$Port = 5080,
    [ValidateSet('class-a', 'class-b', 'class-c', 'class-d', 'class-e')]
    [string]$PortPreset,
    [string]$HealthUrl,
    # Legacy task name is kept only so older at-logon autostart can be removed.
    [string]$TaskName = 'UpdateAgent LabManager (headless)',
    [string]$ServiceName = 'UpdateAgentLabManager',
    [switch]$SkipConfigure,
    [switch]$SkipFirewall,
    [switch]$SkipAutoStart,
    [switch]$SkipStart,
    [switch]$DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot

function Assert-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'This script must run from an elevated PowerShell (Run as administrator).'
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

function Resolve-ConfigPath {
    param([string]$Explicit)

    if (-not [string]::IsNullOrWhiteSpace($Explicit)) {
        $full = [IO.Path]::GetFullPath($Explicit)
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
            throw "LabManager appsettings.json not found: $full"
        }
        return $full
    }

    $candidates = @()
    foreach ($root in @(${env:ProgramFiles}, ${env:ProgramFiles(x86)})) {
        if (-not [string]::IsNullOrWhiteSpace($root)) {
            $candidates += (Join-Path $root 'UpdateAgent\LabManager\appsettings.json')
        }
    }
    $candidates += (Join-Path $repoRoot 'publish\labmanager\appsettings.json')

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return [IO.Path]::GetFullPath($candidate)
        }
    }
    throw 'LabManager appsettings.json not found. Install LabManager, run scripts\publish.ps1, or pass -ConfigPath.'
}

function Get-LabManagerListenProfile {
    param([Parameter(Mandatory = $true)][string]$ConfigPath, [Parameter(Mandatory = $true)][int]$Port)

    $result = [pscustomobject]@{
        Scheme = 'http'
        Port = $Port
        HttpsEnabled = $false
        HttpsPort = $null
    }
    if (-not (Test-Path -LiteralPath $ConfigPath -PathType Leaf)) {
        return $result
    }

    $config = Get-Content -LiteralPath $ConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($null -eq $config) { return $result }
    $labProperty = $config.PSObject.Properties['LabManager']
    if ($null -eq $labProperty -or $null -eq $labProperty.Value) { return $result }
    $httpsProperty = $labProperty.Value.PSObject.Properties['Https']
    if ($null -eq $httpsProperty -or $null -eq $httpsProperty.Value) { return $result }
    $enabledProperty = $httpsProperty.Value.PSObject.Properties['Enabled']
    if ($null -eq $enabledProperty -or $enabledProperty.Value -ne $true) { return $result }

    $result.HttpsEnabled = $true
    $result.Scheme = 'https'
    $portProperty = $httpsProperty.Value.PSObject.Properties['Port']
    if ($null -ne $portProperty -and $null -ne $portProperty.Value -and
        "$($portProperty.Value)" -ne '') {
        $result.HttpsPort = [int]$portProperty.Value
    }
    return $result
}

function Test-Health {
    param([string]$Url)

    # Health probes for the lab LAN must not inherit a system proxy.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $probeUri = $null
    if ([Uri]::TryCreate($Url, [UriKind]::Absolute, [ref]$probeUri) -and
        $probeUri.Scheme -eq 'https' -and $probeUri.IsLoopback) {
        # A local HTTPS probe may use a lab self-signed certificate.
        $handler.ServerCertificateCustomValidationCallback = {
            param($request, $certificate, $chain, $sslPolicyErrors)
            return $true
        }
    }
    $client = New-Object System.Net.Http.HttpClient($handler)
    $client.Timeout = [TimeSpan]::FromSeconds(5)
    try {
        $response = $client.GetAsync($Url).GetAwaiter().GetResult()
        if (-not $response.IsSuccessStatusCode) { return $false }
        $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        $payload = $body | ConvertFrom-Json
        if ($null -eq $payload) { return $false }
        $statusProperty = $payload.PSObject.Properties['status']
        $productProperty = $payload.PSObject.Properties['product']
        $versionProperty = $payload.PSObject.Properties['version']
        $portProperty = $payload.PSObject.Properties['port']
        if ($null -ne $portProperty -and [int]$portProperty.Value -ne $Port) { return $false }
        return ($null -ne $statusProperty -and $null -ne $productProperty -and
            $null -ne $versionProperty -and
            [string]$statusProperty.Value -eq 'ok' -and
            [string]$productProperty.Value -eq 'UpdateAgent' -and
            -not [string]::IsNullOrWhiteSpace([string]$versionProperty.Value))
    }
    catch {
        return $false
    }
    finally {
        $client.Dispose()
        $handler.Dispose()
    }
}

function Set-LabManagerSharedDataDirectory {
    param([string]$ConfigPath, [string]$DataDirectory)

    New-Item -ItemType Directory -Force -Path $DataDirectory | Out-Null

    $marker = Join-Path $DataDirectory 'migrated-from-localappdata'
    $legacyDirectory = Join-Path $env:LOCALAPPDATA 'UpdateAgent\LabManager'
    if (-not (Test-Path -LiteralPath $marker) -and
        (Test-Path -LiteralPath $legacyDirectory -PathType Container) -and
        -not (Test-Path -LiteralPath (Join-Path $DataDirectory 'labmanager.db'))) {
        Get-ChildItem -LiteralPath $legacyDirectory -Force |
            Copy-Item -Destination $DataDirectory -Recurse -Force
    }
    if (-not (Test-Path -LiteralPath $marker)) {
        [IO.File]::WriteAllText($marker, 'migrated', (New-Object System.Text.UTF8Encoding($false)))
    }

    # Remove a legacy token override left by an older build.
    $legacyOverride = Join-Path $legacyDirectory 'runtime-admin-token.json'
    if (Test-Path -LiteralPath $legacyOverride) {
        Remove-Item -LiteralPath $legacyOverride -Force
    }

    $currentSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    & icacls $DataDirectory /inheritance:r /grant:r `
        '*S-1-5-32-544:(OI)(CI)(F)' `
        '*S-1-5-18:(OI)(CI)(F)' `
        "*${currentSid}:(OI)(CI)(F)" | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Could not restrict the LabManager data directory ACL: $DataDirectory"
    }

    $config = Get-Content -LiteralPath $ConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $lab = $config.LabManager
    if ($null -eq $lab) {
        $lab = [pscustomobject]@{}
        $config | Add-Member -MemberType NoteProperty -Name 'LabManager' -Value $lab
    }
    if ($lab.PSObject.Properties.Name -contains 'DataDirectory') {
        $lab.DataDirectory = $DataDirectory
    }
    else {
        $lab | Add-Member -MemberType NoteProperty -Name 'DataDirectory' -Value $DataDirectory
    }

    $temp = "$ConfigPath.tmp"
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
    [IO.File]::WriteAllText($temp, ($config | ConvertTo-Json -Depth 12),
        (New-Object System.Text.UTF8Encoding($false)))
    & icacls $temp /inheritance:r /grant:r "*S-1-5-32-544:(F)" "*S-1-5-18:(R)" "*${currentSid}:(R)" | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue
        throw "Could not tighten the appsettings.json ACL. Configuration was not changed."
    }
    Move-Item -LiteralPath $temp -Destination $ConfigPath -Force
}

Assert-Administrator

if (-not [string]::IsNullOrWhiteSpace($PortPreset)) {
    $presetPort = Get-LabManagerPortPresetPort -Preset $PortPreset
    if ($PSBoundParameters.ContainsKey('Port') -and $Port -ne $presetPort) {
        throw "-Port $Port does not match -PortPreset $PortPreset ($presetPort)."
    }
    $Port = $presetPort
}

if ($Port -lt 1025 -or $Port -gt 65535) {
    throw "Port must be between 1025 and 65535: $Port"
}

$configPath = Resolve-ConfigPath -Explicit $ConfigPath
$installDir = Split-Path -Parent $configPath
$serverExe = Join-Path $installDir 'UpdateAgent.LabManager.exe'
$listenProfile = Get-LabManagerListenProfile -ConfigPath $configPath -Port $Port
if ($listenProfile.HttpsEnabled -and $null -ne $listenProfile.HttpsPort -and
    $listenProfile.HttpsPort -ne $Port) {
    throw "LabManager:Https:Port is $($listenProfile.HttpsPort) but -Port is $Port. Pass a matching -Port/-PortPreset or update LabManager:Https:Port."
}
$scheme = $listenProfile.Scheme
if ([string]::IsNullOrWhiteSpace($HealthUrl)) {
    $HealthUrl = "$scheme://127.0.0.1:$Port/api/health"
}

if ($installDir -like "*\publish\labmanager") {
    Write-Warning 'Using a publish folder, not the installed product. Install UpdateAgent.LabManager on the teacher PC for a permanent lab host.'
}
if (-not (Test-Path -LiteralPath $serverExe -PathType Leaf)) {
    Write-Warning "Server executable not found beside the config: $serverExe"
}

# The service runs as LocalSystem, so all LabManager data must live outside a user profile.
$dataDirectory = Join-Path $env:ProgramData 'UpdateAgent\LabManager'
if ($DryRun) {
    Write-Host "[DRY RUN] Would use shared LabManager data directory: $dataDirectory"
}
else {
    Set-LabManagerSharedDataDirectory -ConfigPath $configPath -DataDirectory $dataDirectory
    Write-Host "Shared LabManager data directory: $dataDirectory"
}

if (-not $SkipConfigure) {
    if ($DryRun) {
        Write-Host "[DRY RUN] Would configure $configPath and listen on ${scheme}://0.0.0.0:$Port"
    }
    else {
        & (Join-Path $PSScriptRoot 'configure-labmanager.ps1') `
            -PublishDir $installDir `
            -ListenUrl "${scheme}://0.0.0.0:$Port"
        Write-Host "Configured $configPath" -ForegroundColor Green
    }
}
else {
    Write-Host 'Skipped configuration (-SkipConfigure).'
}

if (-not $SkipFirewall) {
    if ($DryRun) {
        Write-Host "[DRY RUN] Would run allow-labmanager.ps1 -Port $Port"
    }
    else {
        & (Join-Path $PSScriptRoot 'allow-labmanager.ps1') -Port $Port
        Write-Host "Firewall rules ensured for TCP $Port (Domain/Private)." -ForegroundColor Green
    }
}
else {
    Write-Host 'Skipped firewall configuration (-SkipFirewall).'
}

if (-not $SkipAutoStart) {
    if (-not (Test-Path -LiteralPath $serverExe -PathType Leaf)) {
        throw "Cannot register auto-start: $serverExe not found. Use -SkipAutoStart or point -ConfigPath at the installed product."
    }
    if ($DryRun) {
        Write-Host "[DRY RUN] Would register Windows service '$ServiceName' (automatic, LocalSystem)."
        Write-Host "[DRY RUN] Would remove legacy scheduled task '$TaskName' if present."
    }
    else {
        $legacyTask = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
        if ($null -ne $legacyTask) {
            Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
            Write-Host "Removed legacy scheduled task: $TaskName" -ForegroundColor Yellow
        }

        $binaryPath = '"' + $serverExe + '" --headless'
        $existingService = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
        if ($null -eq $existingService) {
            New-Service -Name $ServiceName `
                -BinaryPathName $binaryPath `
                -DisplayName 'UpdateAgent LabManager Service' `
                -Description 'LabManager API server for the UpdateAgent computer lab' `
                -StartupType Automatic | Out-Null
        }
        else {
            # binPath includes --headless so the service never creates a console window.
            & sc.exe config $ServiceName "binPath= $binaryPath" 'start= auto' `
                'DisplayName= UpdateAgent LabManager Service' | Out-Null
            if ($LASTEXITCODE -ne 0) {
                throw "Failed to configure Windows service '$ServiceName' (sc exit $LASTEXITCODE)."
            }
            Set-Service -Name $ServiceName -StartupType Automatic
        }
        & sc.exe description $ServiceName 'LabManager API server for the UpdateAgent computer lab' | Out-Null
        & sc.exe failure $ServiceName reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Null
        & sc.exe failureflag $ServiceName 1 | Out-Null
        Write-Host "Windows service registered: $ServiceName" -ForegroundColor Green
    }
}
else {
    Write-Host 'Skipped auto-start registration (-SkipAutoStart).'
}

if ($DryRun) {
    Write-Host "[DRY RUN] No changes were made. Health check skipped." -ForegroundColor Yellow
    return
}

$healthy = Test-Health -Url $HealthUrl
if (-not $healthy -and -not $SkipStart) {
    $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($null -ne $service) {
        if ($service.Status -eq 'Running') {
            # 설정(포트)이 바뀌었는데 낡은 프로세스가 계속 듣고 있을 수 있어 재시작한다.
            Write-Host "Restarting Windows service '$ServiceName' to apply the new configuration..."
            Restart-Service -Name $ServiceName -Force
            $service.WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
        }
        else {
            Write-Host "Starting Windows service '$ServiceName'..."
            Start-Service -Name $ServiceName
        }
    }
    elseif (Test-Path -LiteralPath $serverExe -PathType Leaf) {
        Write-Host 'Starting the headless LabManager server...'
        Start-Process -FilePath $serverExe -ArgumentList '--headless' -WorkingDirectory $installDir -WindowStyle Hidden
    }
    else {
        throw "Cannot start the server: $serverExe not found."
    }

    $deadline = (Get-Date).AddSeconds(25)
    while (-not (Test-Health -Url $HealthUrl) -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 500
    }
    $healthy = Test-Health -Url $HealthUrl
}

if ($healthy) {
    Write-Host "Health check OK: $HealthUrl" -ForegroundColor Green
}
else {
    throw "Health check failed: $HealthUrl. Check $dataDirectory\logs and the listen URL. Setup is incomplete."
}

Write-Host ''
Write-Host 'Teacher PC setup complete.' -ForegroundColor Green
Write-Host "  Config      : $configPath"
Write-Host "  Listen      : ${scheme}://0.0.0.0:$Port"
Write-Host "  Health      : $HealthUrl"
Write-Host "  Service     : $ServiceName"
Write-Host '  DNS alias   : labmanager -> this PC (or use this PC IP in -LabManagerUrl)'
Write-Host '  Next step   : run scripts\deploy-agents.ps1 on the developer PC'
