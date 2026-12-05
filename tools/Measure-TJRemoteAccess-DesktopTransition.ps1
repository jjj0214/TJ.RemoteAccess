#Requires -Version 5.1
<#
.SYNOPSIS
  Read-only interactive desktop transition measurement for an isolated test PC.
.DESCRIPTION
  Run in the signed-in Server user's Windows session. Trigger the test UAC
  dialog separately, then approve or reject it locally. No pixels, credentials,
  process names, key events, desktop switches, UAC changes or elevation requests.
  A protected/unavailable desktop is NOT proof of UAC versus lock or another
  protected desktop. A completed measurement is NOT a remote-control test.
#>
[CmdletBinding()]
param(
    [ValidateRange(5,300)][int]$DurationSeconds = 120,
    [ValidateRange(100,1000)][int]$IntervalMilliseconds = 200,
    [switch]$RequireTransition
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not [Environment]::UserInteractive -or
    [Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0) {
    [pscustomobject]@{ Probe='TJRA DesktopTransition (READ ONLY)'; Status='NOT_INTERACTIVE';
        SecureDesktopControlVerified=$false } | ConvertTo-Json -Depth 4
    exit 2
}
if (-not ('TJRA.DesktopTransitionProbe' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
namespace TJRA {
    public static class DesktopTransitionProbe {
        [DllImport("user32.dll", SetLastError=true)]
        private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll", EntryPoint="GetUserObjectInformationW", CharSet=CharSet.Unicode, SetLastError=true)]
        private static extern bool GetUserObjectInformation(IntPtr desktop, int index, StringBuilder name, uint size, out uint required);
        [DllImport("user32.dll", SetLastError=true)]
        private static extern bool CloseDesktop(IntPtr desktop);
        public static string Observe() {
            IntPtr desktop = OpenInputDesktop(0, false, 0x0001);
            if (desktop == IntPtr.Zero) return "ProtectedOrUnavailable";
            try {
                var name = new StringBuilder(96);
                uint required;
                if (!GetUserObjectInformation(desktop, 2, name, (uint)(name.Capacity * 2), out required))
                    return "ProtectedOrUnavailable";
                return string.Equals(name.ToString(), "Default", StringComparison.Ordinal)
                    ? "Default" : "ProtectedOrUnavailable";
            } finally { CloseDesktop(desktop); }
        }
    }
}
'@
}
$events = [Collections.Generic.List[object]]::new()
$clock = [Diagnostics.Stopwatch]::StartNew()
$last = $null
$normalSeen = $false
$protectedAfterNormal = $false
$returnObserved = $false
$samples = 0
while ($clock.Elapsed.TotalSeconds -lt $DurationSeconds) {
    $state = [TJRA.DesktopTransitionProbe]::Observe()
    $samples++
    if ($state -ne $last) {
        $events.Add([pscustomobject]@{ Utc=[DateTime]::UtcNow.ToString('o');
            ElapsedMs=$clock.ElapsedMilliseconds; State=$state })
        if ($state -eq 'Default') {
            if ($protectedAfterNormal) { $returnObserved = $true }
            $normalSeen = $true
        } elseif ($normalSeen) {
            $protectedAfterNormal = $true
        }
        $last = $state
    }
    Start-Sleep -Milliseconds $IntervalMilliseconds
}
[pscustomobject]@{
    Probe = 'TJRA DesktopTransition (READ ONLY)'
    Status = if ($returnObserved) { 'TRANSITION_AND_RETURN_OBSERVED' } else { 'NOT_OBSERVED' }
    Samples = $samples
    IntervalMilliseconds = $IntervalMilliseconds
    DurationMs = $clock.ElapsedMilliseconds
    Events = $events.ToArray()
    SecureDesktopControlVerified = $false
    P2pConnectivityVerified = $false
    Note = 'Observation only; correlate with same-session Server/Viewer logs and local operator evidence.'
} | ConvertTo-Json -Depth 5
if ($RequireTransition -and -not $returnObserved) { exit 2 }
