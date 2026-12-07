#Requires -Version 5.1
<#
.SYNOPSIS
  Read-only ownership, supervision and coexistence probe for Service Preview.
.DESCRIPTION
  Does not start or stop processes, read private certificate keys, or modify
  services, registry, user profiles, or firewall rules.
#>
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$name = 'TJRA.ControlService'
$dir = Join-Path (Join-Path $env:ProgramFiles 'TJ.RemoteAccess') 'ServicePreview'
$exeNames = @(
    'TJ.RemoteAccess.M3.ControlService.exe', 'TJ.RemoteAccess.M3.Agent.exe',
    'TJ.RemoteAccess.Server.exe', 'TJ.RemoteAccess.Viewer.exe', 'TJ.RemoteAccess.Setup.exe',
    'TJ.RemoteAccess.P2p.exe'
)
$files = @()
foreach ($exeName in $exeNames) {
    $path = Join-Path $dir $exeName
    $found = Test-Path -LiteralPath $path -PathType Leaf
    $files += [pscustomobject]@{
        Name = $exeName
        Present = $found
        Sha256 = if ($found) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash } else { $null }
    }
}
$record = Get-CimInstance Win32_Service -Filter "Name='$name'" -ErrorAction SilentlyContinue
$processes = @(Get-Process -Name 'TJ.RemoteAccess.M3.Agent' -ErrorAction SilentlyContinue |
    Select-Object Id, SessionId, ProcessName)
$manifestPath = Join-Path $dir 'manifest.json'
$manifestStatus = 'NotInstalled'
if (Test-Path -LiteralPath $manifestPath -PathType Leaf) {
    try {
        $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
        $manifestStatus = if ($manifest.Artifact -eq 'TJ.RemoteAccess.Service.Preview' -and
                             $manifest.RemoteAccessEnabled -eq $false) {
            'Preview'
        } else { 'INVALID' }
    }
    catch { $manifestStatus = 'INVALID' }
}
$statusFile = Join-Path $dir 'service-status.json'
$runtime = $null
$runtimeStatus = 'NotAvailable'
$uacControlState = 'ServiceStatusUnavailable'
if (Test-Path -LiteralPath $statusFile -PathType Leaf) {
    try {
        $runtime = Get-Content -LiteralPath $statusFile -Raw | ConvertFrom-Json
        if ($runtime.RemoteAccessEnabled -eq $false -and
            $runtime.Component -eq 'TJRA.ControlService') {
            $runtimeStatus = 'Preview'
            # This is reported readiness only, not an authorization decision.
            # Legacy status files do not contain the new diagnostic fields.
            $state = $runtime.PSObject.Properties['UacControlState']
            if ($null -ne $state -and $state.Value -in @(
                'PolicyNotEnrolled','PolicyRejected','PrivilegedWorkerNotImplemented')) {
                $uacControlState = $state.Value
            } else {
                $uacControlState = 'LegacyOrUnknownReadiness'
            }
            $capability = $runtime.PSObject.Properties['SecureDesktopControlAvailable']
            if ($null -eq $capability -or $capability.Value -isnot [bool] -or $capability.Value) {
                $runtimeStatus = 'INVALID'
                $uacControlState = 'UnexpectedCapabilityClaim'
                $runtime = $null
            }
        } else {
            $runtimeStatus = 'INVALID'
            $runtime = $null
        }
    } catch {
        $runtimeStatus = 'INVALID'
        $runtime = $null
    }
}
$ownerPolicyPath = Join-Path $dir 'desktop-host-policy.json'
$operatorPolicyStatus = 'Disabled'
if (Test-Path -LiteralPath $ownerPolicyPath -PathType Leaf) {
    try {
        $operatorPolicy = Get-Content -LiteralPath $ownerPolicyPath -Raw | ConvertFrom-Json
        $operatorPolicyStatus = if ($operatorPolicy.SchemaVersion -eq 1 -and
            $operatorPolicy.EnableSupervisedDesktop -eq $true -and
            $operatorPolicy.Mode -eq 'InteractiveOwnerConsentOnly') {
            'Enabled (local user enrollment also required)'
        } else { 'INVALID' }
    } catch { $operatorPolicyStatus = 'INVALID' }
}
# Read-only system configuration; never infer the current prompt type from it.
$uacPolicy = [ordered]@{
    ReadStatus = 'Unavailable'
    EnableLUA = $null
    PromptOnSecureDesktop = $null
    ConsentPromptBehaviorAdmin = $null
    ConsentPromptBehaviorUser = $null
}
try {
    $systemPolicy = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' -ErrorAction Stop
    foreach ($key in @('EnableLUA','PromptOnSecureDesktop','ConsentPromptBehaviorAdmin','ConsentPromptBehaviorUser')) {
        $property = $systemPolicy.PSObject.Properties[$key]
        if ($null -ne $property -and $property.Value -is [int]) {
            $uacPolicy[$key] = $property.Value
        }
    }
    $uacPolicy.ReadStatus = 'ReadOnlySnapshot'
} catch { }

$hostListeners = @()
try {
    $hostListeners = @(Get-NetTCPConnection -LocalPort 15544 -State Listen -ErrorAction Stop |
        Select-Object LocalAddress, LocalPort, OwningProcess)
} catch { }
$tightVnc = @(Get-CimInstance Win32_Service -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match 'tightvnc|tvnserver' -or
                   $_.DisplayName -match 'tightvnc' } |
    Select-Object Name, State, StartMode)
[pscustomobject]@{
    Probe = 'TJ.RemoteAccess.Service.Preview (READ ONLY)'
    TimeUtc = [DateTime]::UtcNow.ToString('o')
    Service = $name
    ServicePresent = ($null -ne $record)
    ServiceState = if ($null -ne $record) { $record.State } else { 'NotInstalled' }
    StartMode = if ($null -ne $record) { $record.StartMode } else { $null }
    LocalSystemIdentity = if ($null -ne $record) { $record.StartName -eq 'LocalSystem' } else { $null }
    ExecutablePath = if ($null -ne $record) { $record.PathName } else { $null }
    Files = $files
    ManifestStatus = $manifestStatus
    RuntimeStatus = $runtimeStatus
    LastServiceEvent = $runtime
    OperatorDesktopPolicy = $operatorPolicyStatus
    Tcp15544Listeners = $hostListeners
    AgentProcesses = $processes
    TightVncServices = $tightVnc
    RemoteAccessEnabled = $false
    SecureDesktopControlAvailable = $false
    UacControlState = $uacControlState
    SecureDesktopWorkerAvailable = $false
    ConsentPromptClassificationVerified = $false
    ElevatedTransportVerified = $false
    UacPolicy = $uacPolicy
    Note = 'Visible desktop only after TWO opt-ins; Winlogon/UAC never authorized. Listener presence does not imply TLS acceptance.'
} | ConvertTo-Json -Depth 6