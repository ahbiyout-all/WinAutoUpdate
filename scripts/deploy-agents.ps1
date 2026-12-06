<#
.SYNOPSIS
Generates self-contained silent-install packages for student PCs from an inventory CSV.

.DESCRIPTION
For each ComputerName in the CSV, creates <OutputDir>\<ComputerName>\ containing:
  - the Inno Agent setup executable
  - agent-install.ini with the LabManager URL
  - install-agent.cmd, which runs the silent install

The installer reads agent-install.ini from its own folder, so no settings are
passed on the command line.
The INI always carries an IP-based LabManager URL (http://<teacher-IP>:<classroom-port>).
Use -DiscoverLabManager to find the teacher PC on the local subnet, or pass
-LabManagerUrl explicitly. When several LabManagers share one subnet, give each
classroom its own -PortPreset (class-a 5080 .. class-e 5084); discovery then
scans only that preset port instead of every preset port.
Generation is the default and performs
no remote action apart from a preflight check of LabManager /api/health.
Packages can be copied to each PC (USB/RDP) or wrapped by PsExec/WinRM.
Use -ExecuteLocal to run one package on the current PC.

Generation writes deploy\agents\deployment-report.json. The report contains
file hashes and metadata only. -Verify reads that report and checks the
generated files without changing or regenerating anything. -SkipPreflight
bypasses only the generation health check; -Verify re-runs the live LabManager
health check.

The generated report records the installer runtime mode. Default packages expect
a self-contained installer. Pass -FrameworkDependent only when the setup exe was
built with scripts\build-inno.ps1 -FrameworkDependent and the matching Microsoft
.NET Desktop Runtime (win-x64) is installed on every target PC; a mismatch fails
closed. If build-info.json is absent, the mode is reported as unavailable in
the Korean output and is never treated as verified self-contained.

.PARAMETER FrameworkDependent
Require a framework-dependent Agent installer and record that prerequisite in
README.txt and deployment-report.json. This is strictly opt-in.

.PARAMETER Verify
Checks the report, generated files, INI URL, DiscoveryMode, and the live
LabManager /api/health response without modifying files. Cannot be combined
with -ExecuteLocal.

.PARAMETER DiscoverLabManager
When -LabManagerUrl is not supplied, scan the local IPv4 subnet for a LabManager
whose /api/health returns product "UpdateAgent". Without -PortPreset every
preset port (5080-5084) is scanned; with -PortPreset only that classroom port
is scanned. Exactly one IP:port match is written to agent-install.ini. Zero or
multiple matches fail closed. An explicit -LabManagerUrl always wins and skips discovery.

.PARAMETER PortPreset
Named classroom port preset: class-a (5080, default), class-b (5081),
class-c (5082), class-d (5083), class-e (5084). Restricts discovery to that
port and applies that port to an explicit -LabManagerUrl that has no port.
An explicit URL port that disagrees with the preset fails closed.

.PARAMETER LabManagerUrl
Teacher PC base URL, for example http://192.168.0.10:5080. Required unless
-DiscoverLabManager is used. Generated packages always use an IP address or an
explicit URL; DNS aliases are not substituted.

.EXAMPLE
.\scripts\deploy-agents.ps1 -InventoryCsv .\scripts\agents.sample.csv -LabManagerUrl http://192.168.0.10:5080

.EXAMPLE
.\scripts\deploy-agents.ps1 -InventoryCsv .\inventory.csv -LabManagerUrl http://192.168.0.10:5080 -ExecuteLocal -ComputerName STUDENT-01

# Find the teacher PC by preset-port (5080-5084) health checks and write its IP into agent-install.ini.
.\scripts\deploy-agents.ps1 -InventoryCsv .\inventory.csv -DiscoverLabManager

# Skip the remote health check for an offline staging run.
.\scripts\deploy-agents.ps1 -InventoryCsv .\inventory.csv -LabManagerUrl http://192.168.0.10:5080 -SkipPreflight

# Check an existing output folder against its report and re-run the health check.
# No generated file is modified.
.\scripts\deploy-agents.ps1 -Verify
#>
[CmdletBinding()]
param(
    # Required for generation, not used by -Verify.
    [string]$InventoryCsv,

    # Requires a framework-dependent installer and records the runtime prerequisite.
    [switch]$FrameworkDependent,

    # Skips the LabManager /api/health check only.
    [switch]$SkipPreflight,

    # Find the LabManager IP from the local subnet when -LabManagerUrl is omitted.
    [switch]$DiscoverLabManager,

    # Checks the deployment report and files without generating or modifying anything.
    [switch]$Verify,

    [string]$InstallerPath,
    [string]$LabManagerUrl,
    [ValidateSet('class-a', 'class-b', 'class-c', 'class-d', 'class-e')]
    [string]$PortPreset,
    [string]$OutputDir,
    [string]$ComputerName,
    [switch]$ExecuteLocal
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot 'deploy\agents'
}
$OutputDir = [IO.Path]::GetFullPath($OutputDir)

function Assert-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Local execution must run from an elevated PowerShell (Run as administrator).'
    }
}

function Resolve-Installer {
    param([string]$Explicit)

    if (-not [string]::IsNullOrWhiteSpace($Explicit)) {
        $full = [IO.Path]::GetFullPath($Explicit)
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
            throw "Agent installer not found: $full"
        }
        return (Get-Item -LiteralPath $full)
    }

    $artifactDir = Join-Path $repoRoot 'artifacts\inno'
    $candidates = @()
    if (Test-Path -LiteralPath $artifactDir -PathType Container) {
        $candidates = @(Get-ChildItem -LiteralPath $artifactDir -Filter 'UpdateAgent.Agent-Setup-*-x64.exe' -File)
    }
    if ($candidates.Count -eq 0) {
        throw 'No Agent installer found. Run scripts\build-inno.ps1 -AgentOnly or pass -InstallerPath.'
    }

    # Select by parsed version first; a stale file copied later must not win.
    $parsed = @($candidates | ForEach-Object {
        $version = [version]'0.0.0'
        if ($_.Name -match 'Setup-(\d+)\.(\d+)\.(\d+)-x64\.exe$') {
            $version = [version]("$($Matches[1]).$($Matches[2]).$($Matches[3])")
        }
        [pscustomobject]@{ File = $_; Version = $version }
    })
    $sorted = @($parsed | Sort-Object -Property `
        @{Expression = { $_.Version }; Descending = $true}, `
        @{Expression = { $_.File.LastWriteTime }; Descending = $true})
    return $sorted[0].File
}

function Get-InstallerRuntimeMode {
    param([string]$InstallerPath)

    $infoPath = Join-Path (Split-Path -Parent $InstallerPath) 'build-info.json'
    if (-not (Test-Path -LiteralPath $infoPath -PathType Leaf)) { return 'unknown' }
    try {
        $info = Get-Content -LiteralPath $infoPath -Raw | ConvertFrom-Json
    }
    catch {
        return 'unknown'
    }
    $property = $info.PSObject.Properties['selfContained']
    if ($null -eq $property -or $null -eq $property.Value) { return 'unknown' }
    if ($property.Value -isnot [bool]) { return 'unknown' }
    return $(if ($property.Value) { 'self-contained' } else { 'framework-dependent' })
}

function Get-InstallerVersion {
    param([string]$Name)

    if ($Name -match 'Setup-(\d+)\.(\d+)\.(\d+)-x64\.exe$') {
        return "$($Matches[1]).$($Matches[2]).$($Matches[3])"
    }
    return $null
}

function Get-FileSha256 {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "File to hash not found: $Path"
    }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Get-SafeLabManagerUrl {
    param([string]$Url)

    # Drop userinfo before the URL reaches the report or the health check message.
    return [regex]::Replace($Url, '^([A-Za-z][A-Za-z0-9+.\-]*://)[^/@]*@', '$1')
}

function Get-LabManagerHealthPayload {
    param([string]$Url, [int]$TimeoutSeconds = 5, [int]$ExpectedPort = 0)

    # Lab LAN traffic must bypass any system proxy. Invoke-WebRequest/Invoke-RestMethod
    # inherit proxy settings and can silently break an IP-based connection.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $client = New-Object System.Net.Http.HttpClient($handler)
    $client.Timeout = [TimeSpan]::FromSeconds($TimeoutSeconds)
    try {
        $response = $client.GetAsync($Url).GetAwaiter().GetResult()
        if (-not $response.IsSuccessStatusCode) { return $null }
        $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        $payload = $body | ConvertFrom-Json
        if ($null -eq $payload) { return $null }
        $statusProperty = $payload.PSObject.Properties['status']
        $productProperty = $payload.PSObject.Properties['product']
        $versionProperty = $payload.PSObject.Properties['version']
        if ($null -eq $statusProperty -or $null -eq $productProperty -or $null -eq $versionProperty) {
            return $null
        }
        if ([string]$statusProperty.Value -ne 'ok') { return $null }
        if ([string]$productProperty.Value -ne 'UpdateAgent') { return $null }
        if ([string]::IsNullOrWhiteSpace([string]$versionProperty.Value)) { return $null }
        if ($ExpectedPort -gt 0) {
            $portProperty = $payload.PSObject.Properties['port']
            if ($null -ne $portProperty -and [int]$portProperty.Value -ne $ExpectedPort) { return $null }
        }
        return $payload
    }
    catch {
        return $null
    }
    finally {
        $client.Dispose()
        $handler.Dispose()
    }
}

function Invoke-LabManagerHealthCheck {
    param([string]$BaseUrl)

    $healthUrl = "$BaseUrl/api/health"
    $expectedPort = ([Uri]$BaseUrl).Port
    $payload = Get-LabManagerHealthPayload -Url $healthUrl -TimeoutSeconds 5 -ExpectedPort $expectedPort
    if ($null -eq $payload) {
        throw "Preflight failed: LabManager health check at $healthUrl did not return a valid UpdateAgent response (status=ok, product=UpdateAgent, version non-empty). No packages were created."
    }
}

function Get-SubnetScanAddresses {
    $interfaces = @(Get-NetIPAddress -AddressFamily IPv4 -ErrorAction Stop | Where-Object {
        $_.IPAddress -notlike '127.*' -and
        $_.IPAddress -notlike '169.254.*' -and
        $_.PrefixLength -ge 16 -and $_.PrefixLength -le 30
    })
    if ($interfaces.Count -eq 0) {
        throw 'LabManager discovery needs an IPv4 interface with a /16-/30 prefix. Pass -LabManagerUrl instead.'
    }

    $own = @($interfaces | ForEach-Object { $_.IPAddress })
    $seen = @{}
    $addresses = @()
    foreach ($interface in $interfaces) {
        $hostBits = 32 - [int]$interface.PrefixLength
        $size = [uint64]1 -shl $hostBits
        if ($size -gt 4096) {
            throw "Subnet $($interface.IPAddress)/$($interface.PrefixLength) is too large to scan; pass -LabManagerUrl instead."
        }
        $bytes = [System.Net.IPAddress]::Parse($interface.IPAddress).GetAddressBytes()
        [Array]::Reverse($bytes)
        $value = [uint64][BitConverter]::ToUInt32($bytes, 0)
        $hostMask = (([uint64]1 -shl $hostBits) - 1)
        # PowerShell parses 0xFFFFFFFF as Int32 -1; use the decimal form for UInt64.
        $network = $value -band ([uint64]4294967295 -bxor $hostMask)
        for ($offset = 1; $offset -lt ($size - 1); $offset++) {
            $candidateBytes = [BitConverter]::GetBytes([uint32]($network + $offset))
            [Array]::Reverse($candidateBytes)
            $ip = [System.Net.IPAddress]::new($candidateBytes).ToString()
            if ($own -contains $ip -or $seen.ContainsKey($ip)) { continue }
            $seen[$ip] = $true
            $addresses += $ip
        }
    }
    return $addresses
}

function Test-TcpPortOpen {
    param([string[]]$Addresses, [int]$Port, [int]$TimeoutMs)

    $open = @()
    for ($start = 0; $start -lt $Addresses.Count; $start += 32) {
        $batch = @($Addresses | Select-Object -Skip $start -First 32)
        $pending = @()
        foreach ($address in $batch) {
            $client = New-Object System.Net.Sockets.TcpClient
            try {
                $async = $client.BeginConnect($address, $Port, $null, $null)
                $pending += [pscustomobject]@{ Address = $address; Client = $client; Async = $async }
            }
            catch { $client.Close() }
        }
        $batchStart = Get-Date
        foreach ($entry in $pending) {
            try {
                $remainingMs = [int]($TimeoutMs - ((Get-Date) - $batchStart).TotalMilliseconds)
                if ($remainingMs -lt 0) { $remainingMs = 0 }
                if ($entry.Async.AsyncWaitHandle.WaitOne($remainingMs, $false) -and $entry.Client.Connected) {
                    $open += $entry.Address
                }
            }
            catch { }
            finally { $entry.Client.Close() }
        }
    }
    return $open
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

function Get-LabManagerDiscoveryPorts {
    if (-not [string]::IsNullOrWhiteSpace($PortPreset)) {
        return @(Get-LabManagerPortPresetPort -Preset $PortPreset)
    }
    return @(5080, 5081, 5082, 5083, 5084)
}

function Find-LabManagerAddresses {
    $addresses = @(Get-SubnetScanAddresses)
    $matches = @()
    foreach ($port in @(Get-LabManagerDiscoveryPorts)) {
        $openPorts = @(Test-TcpPortOpen -Addresses $addresses -Port $port -TimeoutMs 400)
        foreach ($address in $openPorts) {
            $health = Get-LabManagerHealthPayload -Url "http://${address}:$port/api/health" -TimeoutSeconds 3 -ExpectedPort $port
            if ($null -ne $health) {
                $matches += "${address}:$port"
            }
        }
    }
    return $matches
}

function Get-RequiredReportValue {
    param([object]$Object, [string]$Name, [string]$Context)

    $property = $Object.PSObject.Properties[$Name]
    if ($null -eq $property -or $null -eq $property.Value) {
        throw "$Context is missing required field '$Name'."
    }
    if ($property.Value -is [string] -and [string]::IsNullOrWhiteSpace([string]$property.Value)) {
        throw "$Context has an empty field '$Name'."
    }
    return $property.Value
}

function Test-PackageFolderName {
    param([string]$Name)

    if ([string]::IsNullOrWhiteSpace($Name) -or $Name -match '[\\/]' -or
        $Name -eq '.' -or $Name -eq '..' -or
        $Name -ne [IO.Path]::GetFileName($Name)) {
        return $false
    }
    return $true
}

function Invoke-DeploymentVerification {
    param([string]$ReportPath)

    if (-not (Test-Path -LiteralPath $ReportPath -PathType Leaf)) {
        throw "Deployment report not found: $ReportPath"
    }
    try {
        $report = Get-Content -LiteralPath $ReportPath -Raw -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
    }
    catch {
        throw "Deployment report is not valid JSON: $ReportPath"
    }
    if ($null -eq $report) { throw "Deployment report is empty: $ReportPath" }

    $expectedCountValue = Get-RequiredReportValue -Object $report -Name 'PackageCount' -Context 'Deployment report'
    $expectedCount = 0
    if (-not [int]::TryParse([string]$expectedCountValue, [ref]$expectedCount)) {
        throw "Deployment report has an invalid PackageCount: $expectedCountValue"
    }
    $reportPackagesValue = Get-RequiredReportValue -Object $report -Name 'Packages' -Context 'Deployment report'
    $reportPackages = @($reportPackagesValue)
    if ($expectedCount -ne $reportPackages.Count) {
        throw "PackageCount ($expectedCount) does not match the Packages array ($($reportPackages.Count))."
    }
    if ($expectedCount -eq 0) {
        throw 'Deployment report contains no packages.'
    }

    $reportInstallerName = [string](Get-RequiredReportValue -Object $report -Name 'InstallerName' -Context 'Deployment report')
    $reportInstallerSha = ([string](Get-RequiredReportValue -Object $report -Name 'InstallerSha256' -Context 'Deployment report')).ToLowerInvariant()
    $reportLabManagerUrl = [string](Get-RequiredReportValue -Object $report -Name 'LabManagerUrl' -Context 'Deployment report')
    $reportUri = $null
    if (-not [Uri]::TryCreate($reportLabManagerUrl, [UriKind]::Absolute, [ref]$reportUri) -or
        ($reportUri.Scheme -ne 'http' -and $reportUri.Scheme -ne 'https')) {
        throw 'Deployment report has an invalid LabManagerUrl.'
    }
    if (-not [string]::IsNullOrEmpty($reportUri.UserInfo)) {
        throw 'Deployment report LabManagerUrl must not contain userinfo.'
    }
    $discoveryProperty = $report.PSObject.Properties['DiscoveryMode']
    if ($null -eq $discoveryProperty -or $null -eq $discoveryProperty.Value) {
        throw 'Deployment report is missing DiscoveryMode.'
    }
    $reportDiscoveryMode = [string]$discoveryProperty.Value
    if (@('explicit', 'discovered') -notcontains $reportDiscoveryMode) {
        throw "Deployment report has an invalid DiscoveryMode: $reportDiscoveryMode"
    }

    # Re-run the live health check so a stale or unreachable report cannot pass verification.
    Invoke-LabManagerHealthCheck -BaseUrl $reportLabManagerUrl

    foreach ($entry in $reportPackages) {
        $computerName = [string](Get-RequiredReportValue -Object $entry -Name 'ComputerName' -Context 'Deployment report package')
        $context = "Package $computerName"
        $packageFolder = [string](Get-RequiredReportValue -Object $entry -Name 'PackageDir' -Context $context)
        if (-not (Test-PackageFolderName -Name $packageFolder)) {
            throw "$context has an unsafe PackageDir: $packageFolder"
        }
        $packageDir = Join-Path $OutputDir $packageFolder
        if (-not (Test-Path -LiteralPath $packageDir -PathType Container)) {
            throw "$context directory not found: $packageDir"
        }

        $installerName = [string](Get-RequiredReportValue -Object $entry -Name 'InstallerName' -Context $context)
        if (-not [string]::Equals($installerName, $reportInstallerName, [StringComparison]::Ordinal)) {
            throw "$context records a different installer name than the deployment report."
        }
        $installerSha = ([string](Get-RequiredReportValue -Object $entry -Name 'InstallerSha256' -Context $context)).ToLowerInvariant()
        if (-not [string]::Equals($installerSha, $reportInstallerSha, [StringComparison]::Ordinal)) {
            throw "$context records a different installer hash than the deployment report."
        }
        $actualInstallerSha = Get-FileSha256 -Path (Join-Path $packageDir $installerName)
        if (-not [string]::Equals($actualInstallerSha, $installerSha, [StringComparison]::Ordinal)) {
            throw "$context installer SHA-256 mismatch: $installerName"
        }

        $configName = [string](Get-RequiredReportValue -Object $entry -Name 'ConfigName' -Context $context)
        $configSha = ([string](Get-RequiredReportValue -Object $entry -Name 'ConfigSha256' -Context $context)).ToLowerInvariant()
        $actualConfigSha = Get-FileSha256 -Path (Join-Path $packageDir $configName)
        if (-not [string]::Equals($actualConfigSha, $configSha, [StringComparison]::Ordinal)) {
            throw "$context config SHA-256 mismatch: $configName"
        }
        $urlLines = @(Get-Content -LiteralPath (Join-Path $packageDir $configName) |
            Where-Object { $_ -match '^\s*LabManagerUrl\s*=' } | Select-Object -First 1)
        if ($urlLines.Count -eq 0) {
            throw "$context config has no LabManagerUrl: $configName"
        }
        $configUrl = (([regex]::Replace($urlLines[0], '^\s*LabManagerUrl\s*=\s*', '') -split ';', 2)[0]).Trim().TrimEnd('/')
        if (-not [string]::Equals($configUrl, $reportLabManagerUrl, [StringComparison]::Ordinal)) {
            throw "$context config LabManagerUrl mismatch: $configName"
        }

        $cmdName = [string](Get-RequiredReportValue -Object $entry -Name 'CmdName' -Context $context)
        if (-not [string]::Equals($cmdName, 'install-agent.cmd', [StringComparison]::Ordinal)) {
            throw "$context has an unsafe CmdName: $cmdName"
        }
        $cmdSha = ([string](Get-RequiredReportValue -Object $entry -Name 'CmdSha256' -Context $context)).ToLowerInvariant()
        $actualCmdSha = Get-FileSha256 -Path (Join-Path $packageDir $cmdName)
        if (-not [string]::Equals($actualCmdSha, $cmdSha, [StringComparison]::Ordinal)) {
            throw "$context install wrapper SHA-256 mismatch: $cmdName"
        }

    }

    $versionProperty = $report.PSObject.Properties['InstallerVersion']
    $versionText = 'not recorded'
    if ($null -ne $versionProperty -and $null -ne $versionProperty.Value) {
        $versionText = [string]$versionProperty.Value
    }
    Write-Host "Verification succeeded: $($reportPackages.Count) package(s) match the deployment report." -ForegroundColor Green
    $runtimeModeProperty = $report.PSObject.Properties['RuntimeMode']
    $runtimeModeText = '확인 불가'
    if ($null -ne $runtimeModeProperty -and $null -ne $runtimeModeProperty.Value) {
        $runtimeModeText = [string]$runtimeModeProperty.Value
    }
    if ($runtimeModeText -eq 'unknown') { $runtimeModeText = '확인 불가' }
    Write-Host "  Report: $ReportPath"
    Write-Host "  Installer: $reportInstallerName (version $versionText)"
    Write-Host "  Runtime: $runtimeModeText"
    Write-Host "  LabManager: $reportLabManagerUrl"
    $discoveryProperty = $report.PSObject.Properties['DiscoveryMode']
    if ($null -ne $discoveryProperty -and $null -ne $discoveryProperty.Value) {
        Write-Host "  Discovery: $($discoveryProperty.Value)"
    }
}

if ($Verify) {
    if ($ExecuteLocal) {
        throw '-Verify cannot be combined with -ExecuteLocal.'
    }
    Invoke-DeploymentVerification -ReportPath (Join-Path $OutputDir 'deployment-report.json')
    return
}

if ($ExecuteLocal) { Assert-Administrator }

$discoveryMode = 'explicit'
if ($DiscoverLabManager -and -not $PSBoundParameters.ContainsKey('LabManagerUrl')) {
    $discoveryMode = 'discovered'
    $discoveryPorts = @(Get-LabManagerDiscoveryPorts)
    Write-Host "Discovering LabManager on TCP ports $($discoveryPorts -join ', ') in the local subnet..." -ForegroundColor Cyan
    $found = @(Find-LabManagerAddresses)
    if ($found.Count -eq 0) {
        throw "LabManager discovery found no matching host on TCP ports $($discoveryPorts -join ', '). Pass -LabManagerUrl http://<IP>:<port> explicitly or -PortPreset class-a..class-e."
    }
    if ($found.Count -gt 1) {
        throw ("LabManager discovery found {0} candidates ({1}). Pass -LabManagerUrl http://<IP>:<port> explicitly or -PortPreset class-a..class-e." -f
            $found.Count, ($found -join ', '))
    }
    $LabManagerUrl = "http://$($found[0])"
    Write-Host "  Found LabManager: $LabManagerUrl" -ForegroundColor Green
}
elseif ($DiscoverLabManager) {
    $discoveryMode = 'explicit'
    Write-Host 'Explicit -LabManagerUrl supplied; skipping discovery.' -ForegroundColor Yellow
}
elseif (-not $PSBoundParameters.ContainsKey('LabManagerUrl')) {
    throw 'LabManagerUrl is required. Pass -LabManagerUrl http://<teacher-IP>:5080 or -DiscoverLabManager. DNS aliases are not used by deployment packages.'
}

$LabManagerUrl = $LabManagerUrl.Trim().TrimEnd('/')
$uri = $null
if (-not [Uri]::TryCreate($LabManagerUrl, [UriKind]::Absolute, [ref]$uri) -or
    ($uri.Scheme -ne 'http' -and $uri.Scheme -ne 'https')) {
    throw 'LabManagerUrl must be an absolute http/https URL without credentials.'
}
if (-not [string]::IsNullOrEmpty($uri.UserInfo)) {
    throw 'LabManagerUrl must not contain userinfo (user:password@host); credentials are never written to agent-install.ini.'
}
if (-not [string]::IsNullOrWhiteSpace($PortPreset)) {
    $presetPort = Get-LabManagerPortPresetPort -Preset $PortPreset
    $authority = $uri.Authority
    $hasExplicitPort = if ($authority.StartsWith('[')) {
        $authority -match '^\[[^\]]+\]:\d+$'
    }
    else {
        $authority -match ':\d+$'
    }
    if (-not $hasExplicitPort) {
        $uriBuilder = [UriBuilder]::new($uri)
        $uriBuilder.Port = $presetPort
        $LabManagerUrl = $uriBuilder.Uri.AbsoluteUri.TrimEnd('/')
        $uri = $uriBuilder.Uri
    }
    elseif ($uri.Port -ne $presetPort) {
        throw "-LabManagerUrl port $($uri.Port) does not match -PortPreset $PortPreset ($presetPort)."
    }
}
$safeLabManagerUrl = Get-SafeLabManagerUrl -Url $LabManagerUrl

if ([string]::IsNullOrWhiteSpace($InventoryCsv)) {
    throw 'InventoryCsv is required for package generation.'
}
if (-not (Test-Path -LiteralPath $InventoryCsv -PathType Leaf)) {
    throw "Inventory CSV not found: $InventoryCsv"
}
$inventoryPath = [IO.Path]::GetFullPath($InventoryCsv)
$rows = @(Import-Csv -LiteralPath $inventoryPath)
if ($rows.Count -eq 0) {
    throw "Inventory CSV has no data rows: $inventoryPath"
}
if ($rows[0].PSObject.Properties.Name -notcontains 'ComputerName') {
    throw 'Inventory CSV must have a ComputerName column (see scripts\agents.sample.csv).'
}

$targets = @()
foreach ($row in $rows) {
    $name = ([string]$row.ComputerName).Trim()
    if ([string]::IsNullOrWhiteSpace($name)) {
        throw 'Inventory CSV contains an empty ComputerName.'
    }
    $properties = $row.PSObject.Properties.Name
    $mac = if ($properties -contains 'MAC') { ([string]$row.MAC).Trim() } else { '' }
    $ip = if ($properties -contains 'IP') { ([string]$row.IP).Trim() } else { '' }
    $safeName = [regex]::Replace($name, '[^A-Za-z0-9._-]', '_')
    $targets += [pscustomobject]@{ ComputerName = $name; SafeName = $safeName; MAC = $mac; IP = $ip }
}

if ($PSBoundParameters.ContainsKey('ComputerName')) {
    $targets = @($targets | Where-Object { $_.ComputerName -ieq $ComputerName })
    if ($targets.Count -eq 0) {
        throw "ComputerName not found in inventory: $ComputerName"
    }
}

$uniqueNames = @($targets | ForEach-Object { $_.ComputerName } | Sort-Object -Unique)
if ($uniqueNames.Count -ne $targets.Count) {
    throw 'Inventory CSV contains duplicate ComputerName values.'
}
$safeCollisions = @($targets | Group-Object -Property SafeName -CaseSensitive:$false |
    Where-Object { $_.Count -gt 1 })
if ($safeCollisions.Count -gt 0) {
    throw ("Inventory names map to duplicate package folders: {0}" -f
        (($safeCollisions | ForEach-Object { $_.Name }) -join ', '))
}

$installer = Resolve-Installer -Explicit $InstallerPath
$installerRuntimeMode = Get-InstallerRuntimeMode -InstallerPath $installer.FullName
if ($FrameworkDependent -and $installerRuntimeMode -ne 'framework-dependent') {
    $message = ("Cannot verify a framework-dependent installer: {0} has runtime mode '{1}'. " +
        "Rebuild with scripts\build-inno.ps1 -FrameworkDependent and confirm that the matching " +
        "Microsoft .NET Desktop Runtime (win-x64) is installed on every target PC.") -f
        $installer.FullName, $installerRuntimeMode
    throw $message
}
if ((-not $FrameworkDependent) -and $installerRuntimeMode -eq 'framework-dependent') {
    $message = ("A framework-dependent installer was selected: {0}. Pass -FrameworkDependent only after " +
        "confirming that the matching Microsoft .NET Desktop Runtime (win-x64) is installed on every " +
        "target PC, or rebuild with scripts\build-inno.ps1 without that switch.") -f
        $installer.FullName
    throw $message
}

$runtimeNote = switch ($installerRuntimeMode) {
    'framework-dependent' {
        '대상 PC에 Microsoft .NET Desktop Runtime(win-x64, runtimeconfig 지정 버전 이상) 사전 설치 필요'
    }
    'self-contained' {
        '자체 포함 패키지: 대상 PC에 .NET 런타임 불필요'
    }
    default {
        '런타임 모드 확인 불가: build-info.json에서 self-contained 여부를 확인할 수 없음'
    }
}
$runtimeRequirement = switch ($installerRuntimeMode) {
    'framework-dependent' { 'Microsoft .NET Desktop Runtime (win-x64) must be preinstalled' }
    'self-contained' { 'none (runtime bundled)' }
    default { '확인 불가' }
}

# Fail closed before creating the output directory or any package.
$preflightPerformed = -not $SkipPreflight
if ($preflightPerformed) {
    Invoke-LabManagerHealthCheck -BaseUrl $safeLabManagerUrl
}

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

$cmdTemplate = @'
@echo off
setlocal EnableDelayedExpansion
net session >nul 2>&1
if errorlevel 1 (
  echo [UpdateAgent] Run this script from an elevated command prompt.
  exit /b 1
)

set "PKG=%~dp0"
set "SETUP=%PKG%__SETUP__"
set "CONFIG=%PKG%agent-install.ini"

if not exist "%SETUP%" (
  echo [UpdateAgent] Installer not found: %SETUP%
  exit /b 2
)
if not exist "%CONFIG%" (
  echo [UpdateAgent] Install config not found: %CONFIG%
  exit /b 2
)
echo [UpdateAgent] Installing Agent for __PC__
echo [UpdateAgent] Settings: %CONFIG%
"%SETUP%" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
if errorlevel 1 (
  echo [UpdateAgent] Install failed with code !ERRORLEVEL!.
  echo [UpdateAgent] Setup log: %TEMP%\Setup Log ^<date^>.txt
  exit /b 3
)
echo [UpdateAgent] Confirm this PC appears online in the LabManager within 90 seconds.
endlocal
'@

$iniTemplate = @'
[Agent]
LabManagerUrl=__URL__
'@

$installerSha256 = Get-FileSha256 -Path $installer.FullName
$installerVersion = Get-InstallerVersion -Name $installer.Name
$reportPackages = @()
$packages = @()
foreach ($target in $targets) {
    $safeName = $target.SafeName
    $packageDir = Join-Path $OutputDir $safeName

    # Regeneration must never leave an older setup exe behind.
    # Verify the target is a direct child of OutputDir before removing anything.
    $fullPackageDir = [IO.Path]::GetFullPath($packageDir)
    $packageParent = [IO.Path]::GetDirectoryName($fullPackageDir.TrimEnd([IO.Path]::DirectorySeparatorChar))
    if (-not [string]::Equals(
            $packageParent, $OutputDir.TrimEnd([IO.Path]::DirectorySeparatorChar),
            [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to remove a package path outside $OutputDir : $fullPackageDir"
    }
    if (Test-Path -LiteralPath $fullPackageDir) {
        if (-not (Test-Path -LiteralPath $fullPackageDir -PathType Container)) {
            throw "Package path is not a directory: $fullPackageDir"
        }
        Remove-Item -LiteralPath $fullPackageDir -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $fullPackageDir | Out-Null

    Copy-Item -LiteralPath $installer.FullName -Destination (Join-Path $fullPackageDir $installer.Name) -Force

    $cmd = $cmdTemplate.
        Replace('__SETUP__', $installer.Name).
        Replace('__PC__', $safeName)
    $cmd = [regex]::Replace($cmd, "\r?\n", "`r`n")
    [IO.File]::WriteAllText((Join-Path $fullPackageDir 'install-agent.cmd'), $cmd, (New-Object System.Text.UTF8Encoding($false)))

    $ini = [regex]::Replace(
        $iniTemplate.Replace('__URL__', $LabManagerUrl),
        "\r?\n", "`r`n")
    [IO.File]::WriteAllText((Join-Path $fullPackageDir 'agent-install.ini'), $ini, (New-Object System.Text.UTF8Encoding($false)))

    $packageInstallerSha = Get-FileSha256 -Path (Join-Path $fullPackageDir $installer.Name)
    $configSha = Get-FileSha256 -Path (Join-Path $fullPackageDir 'agent-install.ini')
    $reportPackages += [pscustomobject]@{
        ComputerName    = $target.ComputerName
        PackageDir      = $safeName
        InstallerName   = $installer.Name
        InstallerSha256 = $packageInstallerSha
        ConfigName      = 'agent-install.ini'
        ConfigSha256    = $configSha
        CmdName         = 'install-agent.cmd'
        CmdSha256       = Get-FileSha256 -Path (Join-Path $fullPackageDir 'install-agent.cmd')
    }

    $packages += [pscustomobject]@{
        ComputerName = $target.ComputerName
        PackageDir   = $fullPackageDir
        MAC          = $target.MAC
        IP           = $target.IP
    }
}

$manifestPath = Join-Path $OutputDir 'manifest.csv'
$packages | Select-Object ComputerName, IP, MAC, PackageDir | Export-Csv -LiteralPath $manifestPath -NoTypeInformation -Encoding UTF8

$readme = @'
UpdateAgent student agent deployment packages
=============================================

Each <ComputerName> folder contains:
  UpdateAgent.Agent-Setup-<version>-x64.exe  silent installer
  agent-install.ini                          LabManager URL
  install-agent.cmd                          elevated silent install

런타임: __RUNTIME_NOTE__

Run install-agent.cmd on the matching student PC from an elevated prompt.
The installer reads agent-install.ini from its own folder, so no settings are
passed on the command line.
agent-install.ini uses an IP-based LabManager URL (http://<teacher-IP>:5080).
Generate with -DiscoverLabManager to find the teacher PC automatically, or
pass -LabManagerUrl explicitly when automatic detection is unavailable.

Protect this output folder and delete it after the rollout is verified.
See docs/DEPLOYMENT.md for the full lab runbook.
'@
$readme = $readme.Replace('__RUNTIME_NOTE__', $runtimeNote)
[IO.File]::WriteAllText((Join-Path $OutputDir 'README.txt'), $readme, (New-Object System.Text.UTF8Encoding($false)))

# Hashes and metadata only.
$deploymentReport = [ordered]@{
    GeneratedAtUtc      = [DateTime]::UtcNow.ToString('o')
    InstallerName       = $installer.Name
    InstallerVersion    = $installerVersion
    InstallerSha256     = $installerSha256
    RuntimeMode         = $installerRuntimeMode
    RuntimeRequirement  = $runtimeRequirement
    LabManagerUrl       = $safeLabManagerUrl
    DiscoveryMode       = $discoveryMode
    Preflight           = $preflightPerformed
    PackageCount        = $packages.Count
    Packages            = @($reportPackages)
}
$reportPath = Join-Path $OutputDir 'deployment-report.json'
$reportJson = $deploymentReport | ConvertTo-Json -Depth 6
[IO.File]::WriteAllText($reportPath, $reportJson + "`r`n", (New-Object System.Text.UTF8Encoding($false)))

Write-Host ''
Write-Host "Generated $($packages.Count) agent package(s) in $OutputDir" -ForegroundColor Green
Write-Host "  Installer : $($installer.Name)"
$runtimeDisplay = if ($installerRuntimeMode -eq 'unknown') { '확인 불가' } else { $installerRuntimeMode }
Write-Host "  Runtime   : $runtimeDisplay"
Write-Host "  LabManager: $LabManagerUrl"
foreach ($package in $packages) {
    Write-Host "  $($package.ComputerName) -> $($package.PackageDir)"
}
Write-Host ''

if ($ExecuteLocal) {
    if ($packages.Count -ne 1) {
        throw 'Use -ComputerName to select exactly one PC when -ExecuteLocal is set.'
    }
    $localCmd = Join-Path $packages[0].PackageDir 'install-agent.cmd'
    Write-Host ''
    Write-Host "Running $localCmd on this PC..." -ForegroundColor Cyan
    & cmd.exe /c "`"$localCmd`""
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        throw "Local install failed (exit code $exitCode)."
    }
    Write-Host 'Local install completed.' -ForegroundColor Green
}
