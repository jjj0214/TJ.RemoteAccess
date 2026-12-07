#Requires -Version 5.1
<#
.SYNOPSIS
  Read-only CPU, memory, handle and GDI sampling for TJ.RemoteAccess or TightVNC.
.DESCRIPTION
  Detects processes that launch during sampling, warns if the requested
  Server/Viewer was not observed, and reports both raw samples and a summary.
  No TJRA processes, certificates, firewall rules or services are modified.
.EXAMPLE
  .\tools\Measure-TJRemoteAccess-Preview.ps1 -Target Server -DurationSeconds 120 -IntervalSeconds 10 -WarmupSeconds 10 -Label "1 Viewer"
.EXAMPLE
  .\tools\Measure-TJRemoteAccess-Preview.ps1 -Target Viewer -DurationSeconds 600 -IntervalSeconds 10 -SummaryOnly
.EXAMPLE
  .\tools\Measure-TJRemoteAccess-Preview.ps1 -Product TightVNC -Target Server -DurationSeconds 120 -IntervalSeconds 2 -RequireSteadyState
#>
[CmdletBinding()]
param(
    [ValidateSet('Both', 'Server', 'Viewer', 'Agent', 'Service', 'All')]
    [string]$Target = 'Both',
    [ValidateRange(5, 86400)][int]$DurationSeconds = 30,
    [ValidateRange(1, 120)][int]$IntervalSeconds = 5,
    [ValidateRange(0, 120)][int]$WarmupSeconds = 0,
    [ValidateLength(0, 64)][string]$Label = '',
    [switch]$SummaryOnly,
    [ValidateSet('TJRemoteAccess','TightVNC')][string]$Product = 'TJRemoteAccess',
    [switch]$RequireSteadyState
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($Product -eq 'TightVNC' -and $Target -notin @('Both','Server','Viewer')) {
    throw 'TightVNC comparison supports Both, Server or Viewer only.'
}
$serverName = if ($Product -eq 'TightVNC') { 'tvnserver' } else { 'TJ.RemoteAccess.Server' }
$viewerName = if ($Product -eq 'TightVNC') { 'tvnviewer' } else { 'TJ.RemoteAccess.Viewer' }
$names = switch ($Target) {
    'Server' { @($serverName) }
    'Viewer'  { @($viewerName) }
    'Agent'   { @('TJ.RemoteAccess.M3.Agent') }
    'Service' { @('TJ.RemoteAccess.M3.ControlService') }
    'All'     { @('TJ.RemoteAccess.Server', 'TJ.RemoteAccess.Viewer',
                  'TJ.RemoteAccess.M3.Agent', 'TJ.RemoteAccess.M3.ControlService') }
    default   { @($serverName, $viewerName) }
}
$cores = [math]::Max(1, [Environment]::ProcessorCount)
$warnings = @()
$baseline = @{}
$rows = @()
$guiAvailable = $false
try {
    if (-not ('TJRAPreviewResourceCounters' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TJRAPreviewResourceCounters
{
    [DllImport("user32.dll", SetLastError = true)]
    public static extern int GetGuiResources(IntPtr processHandle, int flags);
}
'@ -ErrorAction Stop
    }
    $guiAvailable = $true
} catch {
    $warnings += 'GDI/USER objects unavailable: Windows user32 diagnostic helper could not load.'
}
if ($WarmupSeconds -gt 0) {
    Start-Sleep -Seconds $WarmupSeconds
}
$startedUtc = [DateTime]::UtcNow
$clock = [Diagnostics.Stopwatch]::StartNew()
$initialProcesses = @(Get-Process -Name $names -ErrorAction SilentlyContinue)
$initialProcessCount = $initialProcesses.Count
$initialKeys = @(
    foreach ($p in $initialProcesses) {
        try { ([string]$p.Id + ':' + $p.StartTime.ToUniversalTime().Ticks) }
        catch { 'UNKNOWN:' + $p.Id }
        finally { $p.Dispose() }
    }
)
if ($initialProcessCount -eq 0) {
    $warnings += 'No requested process was running when measurement began; startup samples cannot establish steady-state trends.'
}
while ($clock.Elapsed.TotalSeconds -lt $DurationSeconds) {
    $remaining = [math]::Max(0, $DurationSeconds - $clock.Elapsed.TotalSeconds)
    Start-Sleep -Milliseconds ([int][math]::Min($IntervalSeconds * 1000, $remaining * 1000))
    $atUtc = [DateTime]::UtcNow
    $atSeconds = $clock.Elapsed.TotalSeconds
    $processes = @(Get-Process -Name $names -ErrorAction SilentlyContinue)
    $samples = @()
    foreach ($process in $processes) {
        try {
            $processStarted = $null
            try { $processStarted = $process.StartTime.ToUniversalTime() } catch { }
            $identity = [string]$process.Id
            $startedIso = $null
            if ($null -ne $processStarted) {
                $identity = $identity + ':' + $processStarted.Ticks
                $startedIso = $processStarted.ToString('o')
            }
            $cpuSec = [double]$process.CPU
            $cpuPercent = $null
            if ($null -ne $processStarted -and $baseline.ContainsKey($identity)) {
                $previous = $baseline[$identity]
                $deltaWallSec = $atSeconds - $previous.SampleSeconds
                $deltaCpuSec = $cpuSec - $previous.CpuSeconds
                if ($deltaWallSec -gt 0 -and $deltaCpuSec -ge 0) {
                    $cpuPercent = [math]::Round(
                        [math]::Min(100.0, 100.0 * $deltaCpuSec / ($deltaWallSec * $cores)), 2)
                }
            }
            $baseline[$identity] = [pscustomobject]@{
                SampleSeconds = $atSeconds
                CpuSeconds = $cpuSec
            }
            $gdiObjects = $null
            $userObjects = $null
            if ($guiAvailable) {
                try {
                    $gdiObjects = [TJRAPreviewResourceCounters]::GetGuiResources($process.Handle, 0)
                    $userObjects = [TJRAPreviewResourceCounters]::GetGuiResources($process.Handle, 1)
                } catch { }
            }
            $samples += [pscustomobject]@{
                Process = [string]$process.ProcessName
                PID = [int]$process.Id
                SessionKey = $identity
                ProcessStartUtc = $startedIso
                StartedDuringMeasurement = ($null -ne $processStarted -and $processStarted -ge $startedUtc)
                MachineCPUPercent = $cpuPercent
                WorkingSetMB = [math]::Round($process.WorkingSet64 / 1MB, 1)
                PrivateMemoryMB = [math]::Round($process.PrivateMemorySize64 / 1MB, 1)
                Threads = [int]$process.Threads.Count
                Handles = [int]$process.HandleCount
                GdiObjects = $gdiObjects
                UserObjects = $userObjects
                ElapsedMs = [math]::Round($atSeconds * 1000, 1)
                UtcTime = $atUtc.ToString('o')
            }
        } catch {
            # The process may exit or restart while the snapshot is being read.
        }
        finally {
            $process.Dispose()
        }
    }
    $rows += [pscustomobject]@{
        UtcTime = $atUtc.ToString('o')
        ElapsedMs = [math]::Round($atSeconds * 1000, 1)
        Processes = $samples
    }
}
$clock.Stop()
$all = @(
    foreach ($sample in $rows) {
        foreach ($p in $sample.Processes) { $p }
    }
)
$summaries = @()
foreach ($group in @($all | Group-Object -Property SessionKey)) {
    $ordered = @($group.Group | Sort-Object -Property ElapsedMs)
    $first = $ordered[0]
    $last = $ordered[$ordered.Count - 1]
    $cpuValues = @($ordered | Where-Object { $null -ne $_.MachineCPUPercent } |
        ForEach-Object { $_.MachineCPUPercent })
    $avgCpu = $null
    $maxCpu = $null
    $p95Cpu = $null
    if ($cpuValues.Count -gt 0) {
        $avgCpu = [math]::Round(($cpuValues | Measure-Object -Average).Average, 2)
        $orderedCpu = @($cpuValues | Sort-Object)
        $maxCpu = $orderedCpu[$orderedCpu.Count - 1]
        $p95Cpu = $orderedCpu[[int][math]::Ceiling($orderedCpu.Count * 0.95) - 1]
    }
    $gdiChange = $null
    $userChange = $null
    if ($null -ne $first.GdiObjects -and $null -ne $last.GdiObjects) {
        $gdiChange = $last.GdiObjects - $first.GdiObjects
    }
    if ($null -ne $first.UserObjects -and $null -ne $last.UserObjects) {
        $userChange = $last.UserObjects - $first.UserObjects
    }
    $summaries += [pscustomobject]@{
        Process = $first.Process
        PID = $first.PID
        ProcessStartUtc = $first.ProcessStartUtc
        StartedDuringMeasurement = $first.StartedDuringMeasurement
        SampleCount = $ordered.Count
        AverageMachineCPUPercent = $avgCpu
        P95MachineCPUPercent = $p95Cpu
        MaxMachineCPUPercent = $maxCpu
        CpuIntervalCount = $cpuValues.Count
        PeakWorkingSetMB = ($ordered | Measure-Object -Property WorkingSetMB -Maximum).Maximum
        PeakPrivateMemoryMB = ($ordered | Measure-Object -Property PrivateMemoryMB -Maximum).Maximum
        FirstWorkingSetMB = $first.WorkingSetMB
        LastWorkingSetMB = $last.WorkingSetMB
        WorkingSetChangeMB = [math]::Round($last.WorkingSetMB - $first.WorkingSetMB, 1)
        FirstPrivateMemoryMB = $first.PrivateMemoryMB
        LastPrivateMemoryMB = $last.PrivateMemoryMB
        PrivateMemoryChangeMB = [math]::Round($last.PrivateMemoryMB - $first.PrivateMemoryMB, 1)
        FirstHandles = $first.Handles
        LastHandles = $last.Handles
        HandleChange = $last.Handles - $first.Handles
        GdiObjectChange = $gdiChange
        UserObjectChange = $userChange
        FirstObservedUtc = $first.UtcTime
        LastObservedUtc = $last.UtcTime
    }
}
if ($all.Count -eq 0) {
    $warnings += 'No target process was observed. Run this script on the PC where that component is running.'
}
$serverObserved = @($all | Where-Object {
    $_.Process -eq $serverName
}).Count -gt 0
if ($Target -in @('Both','Server','All') -and -not $serverObserved) {
    $warnings += 'Server NOT observed. Shared desktop capture CPU cannot be evaluated from this measurement.'
}
if (@($all | Where-Object { $_.StartedDuringMeasurement }).Count -gt 0) {
    $warnings += 'One or more processes started during the measurement; early resource growth may be startup initialization.'
}
if ($DurationSeconds -lt 120) {
    $warnings += 'Measurement shorter than 120 seconds; resource changes alone do not establish a memory or handle leak.'
}
# A comparison is valid only when each expected process role was present
# throughout, the exact PID/start-time identity set stayed constant, and
# CPU deltas have at least two valid intervals per process.
$coverage = @(
    foreach ($name in $names) {
        $observedRows = @($rows | Where-Object {
            @($_.Processes | Where-Object { $_.Process -eq $name }).Count -gt 0
        }).Count
        [pscustomobject]@{ Process = $name; SamplesObserved = $observedRows; SamplesExpected = $rows.Count }
    }
)
$stable = $rows.Count -ge 3 -and $initialKeys.Count -gt 0 -and
    @($initialKeys | Where-Object { $_ -like 'UNKNOWN:*' }).Count -eq 0
if ($stable) {
    foreach ($row in $rows) {
        $keys = @($row.Processes | ForEach-Object { $_.SessionKey })
        if ($keys.Count -ne $initialKeys.Count -or
            @($keys | Where-Object { $_ -notin $initialKeys }).Count -gt 0) {
            $stable = $false; break
        }
    }
}
if (@($coverage | Where-Object { $_.SamplesObserved -ne $_.SamplesExpected }).Count -gt 0 -or
    @($summaries | Where-Object { $_.CpuIntervalCount -lt 2 -or $_.SampleCount -ne $rows.Count -or
        $_.CpuIntervalCount -ne ($_.SampleCount - 1) }).Count -gt 0) {
    $stable = $false
}
$measurementStatus = if ($all.Count -eq 0) { 'NOT_OBSERVED' }
    elseif ($stable) { 'STEADY_STATE_SAMPLES' } else { 'INCOMPLETE' }
if (-not $stable) { $warnings += 'Do not compare this run as steady state: required roles, stable process identities or CPU intervals are missing.' }
$outputSamples = $rows
if ($SummaryOnly) { $outputSamples = @() }
[pscustomobject]@{
    Probe = if ($Product -eq 'TJRemoteAccess') { 'TJ.RemoteAccess Preview process sample (READ ONLY)' } else { 'TightVNC process sample (READ ONLY)' }
    Product = $Product
    MeasurementStatus = $measurementStatus
    ExpectedProcessCoverage = $coverage
    ActualDurationSeconds = [math]::Round($clock.Elapsed.TotalSeconds, 3)
    Label = $Label
    Target = $Target
    MeasurementStartedUtc = $startedUtc.ToString('o')
    DurationSeconds = $DurationSeconds
    IntervalSeconds = $IntervalSeconds
    WarmupSeconds = $WarmupSeconds
    LogicalProcessors = $cores
    InitialMatchingProcessCount = $initialProcessCount
    ServerObserved = $serverObserved
    GdiUserCountersAvailable = $guiAvailable
    ProcessSummaries = $summaries
    Warnings = $warnings
    Samples = $outputSamples
    Note = 'CPU is normalized to all logical processors. First CPU delta is null. Compare the same PC, resolution, workload and viewer count. Resource sampling is not end-to-end input latency or proof of leaks.'
} | ConvertTo-Json -Depth 8
if ($RequireSteadyState -and -not $stable) { exit 2 }