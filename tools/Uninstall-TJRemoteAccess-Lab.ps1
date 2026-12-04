#Requires -Version 5.1
<#
  Removes only CURRENT-USER legacy Lab binaries, shortcuts and the
  matching Lab logon task. Preserves both Lab and Preview user settings,
  certificates, pairing material and every Windows service/firewall rule.
  Never terminates a running program.
#>
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Assert-LabStopped {
    $running = @(Get-Process -ErrorAction Stop | Where-Object {
        $_.ProcessName -in @('TJ.RemoteAccess.Lab.Server','TJ.RemoteAccess.Lab.Viewer','TJ.RemoteAccess.Lab.Setup')
    })
    if ($running.Count -gt 0) {
        $names = ($running | ForEach-Object { '{0} (PID {1})' -f $_.ProcessName,$_.Id }) -join ', '
        throw "Exit legacy Lab processes before removal: $names"
    }
}

# Do not recursively delete through a junction, symlink or other reparse
# point, including one in the root path. Inspect directories one level at
# a time instead of following links during a recursive enumeration.
function Assert-SafeTree([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $root = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
    if (-not $root.PSIsContainer) { throw "Unexpected non-directory Lab path: $Path" }
    $cursor = $root
    while ($null -ne $cursor) {
        if ($cursor.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Refusing legacy cleanup through a reparse point: $($cursor.FullName)"
        }
        $cursor = $cursor.Parent
    }
    $pending = New-Object 'System.Collections.Generic.Stack[System.IO.DirectoryInfo]'
    $pending.Push($root)
    while ($pending.Count -gt 0) {
        $dir = $pending.Pop()
        foreach ($item in @(Get-ChildItem -LiteralPath $dir.FullName -Force -ErrorAction Stop)) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Refusing legacy cleanup with a reparse point: $($item.FullName)"
            }
            if ($item.PSIsContainer) { $pending.Push($item) }
        }
    }
}

Assert-LabStopped
$install = Join-Path $env:LOCALAPPDATA 'Programs\TJ.RemoteAccess.Lab'
$menu = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\TJ.RemoteAccess Lab'
$taskName = 'TJ.RemoteAccess.Lab.CurrentUser.Server'
$serverExe = Join-Path $install 'Server\TJ.RemoteAccess.Lab.Server.exe'
Assert-SafeTree $install
Assert-SafeTree $menu

# Inspect the scheduler without silently treating access errors as absence.
# Only the exact root task and current account's known Lab binary qualify.
if (-not (Get-Command Get-ScheduledTask -ErrorAction SilentlyContinue)) {
    throw 'Cannot verify Lab startup task: Windows ScheduledTasks module unavailable.'
}
$tasks = @(Get-ScheduledTask -ErrorAction Stop | Where-Object {
    $_.TaskName -eq $taskName -and $_.TaskPath -eq '\'
})
if ($tasks.Count -gt 1) { throw 'Ambiguous Lab startup task; no change made.' }
if ($tasks.Count -eq 1) {
    $task = $tasks[0]
    $command = @($task.Actions)
    $user = [string]$task.Principal.UserId
    $sid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $taskSid = if ($user -match '^S-\d(-\d+)+$') {
        ([System.Security.Principal.SecurityIdentifier]::new($user)).Value
    } else {
        ([System.Security.Principal.NTAccount]::new($user)).Translate(
            [System.Security.Principal.SecurityIdentifier]).Value
    }
    if ($command.Count -ne 1 -or
        -not [string]::Equals(([string]$command[0].Execute).Trim('"'),$serverExe,
            [System.StringComparison]::OrdinalIgnoreCase) -or
        $taskSid -ne $sid) {
        throw 'A task with the Lab name belongs to another program/account. Refusing removal.'
    }
    if ([string]$task.State -eq 'Running') { throw 'The Lab startup task is running. Exit Lab before removal.' }
    Assert-LabStopped
    Unregister-ScheduledTask -TaskName $taskName -TaskPath '\' -Confirm:$false -ErrorAction Stop
    $remaining = @(Get-ScheduledTask -ErrorAction Stop | Where-Object {
        $_.TaskName -eq $taskName -and $_.TaskPath -eq '\'
    })
    if ($remaining.Count -ne 0) { throw 'Lab startup task removal was not confirmed.' }
    Write-Host 'TJRA current-user Lab logon task safely removed.'
}

# Identify links by exact target, not by displayed name. In particular,
# never remove the current Preview shortcuts or another user's Lab install.
$expectedTargets = @('Server','Viewer','Setup') | ForEach-Object {
    Join-Path $install "$_\TJ.RemoteAccess.Lab.$_.exe"
}
$shell = New-Object -ComObject WScript.Shell
function Find-LabLinks([string]$Root,[int]$Depth) {
    if (-not $Root -or -not (Test-Path -LiteralPath $Root -PathType Container)) { return }
    $item = Get-Item -LiteralPath $Root -Force -ErrorAction Stop
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { return }
    foreach ($child in @(Get-ChildItem -LiteralPath $Root -Force -ErrorAction Stop)) {
        if ($child.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
        if ($child.PSIsContainer) {
            if ($Depth -gt 0) { Find-LabLinks $child.FullName ($Depth-1) }
        } elseif ($child.Extension -eq '.lnk') {
            try { $target = [string]$shell.CreateShortcut($child.FullName).TargetPath }
            catch { continue } # unrelated broken shortcuts must not be deleted
            if ($target -and $expectedTargets -contains $target) { $child.FullName }
        }
    }
}
$links = @(
    Find-LabLinks ([Environment]::GetFolderPath('DesktopDirectory')) 0
    Find-LabLinks ([Environment]::GetFolderPath('CommonDesktopDirectory')) 0
    Find-LabLinks ([Environment]::GetFolderPath('StartMenu')) 8
    Find-LabLinks ([Environment]::GetFolderPath('CommonStartMenu')) 8
) | Select-Object -Unique

Assert-LabStopped
Assert-SafeTree $install
if (Test-Path -LiteralPath $install) {
    Remove-Item -LiteralPath $install -Recurse -Force -ErrorAction Stop
}
if (Test-Path -LiteralPath $install) { throw "Legacy Lab path remains: $install" }
foreach ($link in $links) {
    # Check again immediately before removal.
    if (Test-Path -LiteralPath $link -PathType Leaf) {
        $item = Get-Item -LiteralPath $link -Force -ErrorAction Stop
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $expectedTargets -notcontains ([string]$shell.CreateShortcut($link).TargetPath)) {
            throw "Lab shortcut changed during cleanup: $link"
        }
        Remove-Item -LiteralPath $link -Force -ErrorAction Stop
        Write-Host "Removed legacy shortcut: $link"
    }
}
if ((Test-Path -LiteralPath $menu -PathType Container) -and
    @(Get-ChildItem -LiteralPath $menu -Force -ErrorAction Stop).Count -eq 0) {
    Remove-Item -LiteralPath $menu -ErrorAction Stop
}
Write-Host 'LEGACY LAB CLEANUP PASS: current-user binaries and matching shortcuts removed.'
Write-Host 'Manually unpin any obsolete Start/taskbar tiles; unrelated shortcuts were not removed.'
Write-Host 'Lab and Preview settings, certificate store, pairing data, TightVNC, Windows services and firewall are unchanged.'
