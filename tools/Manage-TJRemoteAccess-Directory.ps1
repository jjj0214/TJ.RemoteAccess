#Requires -Version 5.1
# SPDX-License-Identifier: GPL-2.0-or-later
# Local operator console. Uses the existing SSH trust/key, not a remote admin API.
# The key is never copied or saved by this application.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$KeyPath,
    [ValidatePattern('^[a-zA-Z0-9_][a-zA-Z0-9_.-]*@[a-zA-Z0-9][a-zA-Z0-9.-]*$')]
    [string]$SshTarget = 'ubuntu@161.33.174.88',
    [string]$DirectoryUrl = 'https://161.33.174.88:8443'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Run from Windows PowerShell with -STA.'
}
$key = (Resolve-Path -LiteralPath $KeyPath).Path
if (-not (Test-Path -LiteralPath $key -PathType Leaf)) { throw 'Choose an existing local SSH key file.' }
$uri = [Uri]$DirectoryUrl
if (-not $uri.IsAbsoluteUri -or $uri.Scheme -ne 'https' -or
    $uri.UserInfo -or $uri.Query -or $uri.Fragment -or $uri.AbsolutePath -ne '/') {
    throw 'DirectoryUrl must be a trusted HTTPS origin.'
}
if (($SshTarget -split '@')[-1] -ine $uri.Host) {
    throw 'SSH target and HTTPS Directory host must match.'
}
$healthUri = [Uri]::new($uri, '/health')
$ssh = (Get-Command ssh.exe -CommandType Application -ErrorAction Stop).Source
$sshArgs = @('-i', $key, '-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=yes',
    '-o', 'ConnectTimeout=10', '-o', 'ServerAliveInterval=5', '-o', 'ServerAliveCountMax=1')
$admin = 'sudo -n -u tjra-directory /opt/tjra-directory/current/TJ.RemoteAccess.Directory --enrollment-admin /var/lib/tjra-directory/enrollment.json'

function Invoke-DirectorySsh {
    param([Parameter(Mandatory=$true)][string]$Command)
    $lines = @(& $ssh @sshArgs $SshTarget $Command)
    if ($LASTEXITCODE -ne 0) {
        throw ('SSH/command failed (exit ' + $LASTEXITCODE + '). Check the known host key, SSH login and noninteractive sudo.')
    }
    return ($lines -join [Environment]::NewLine)
}
function Get-ReadyHealth {
    $h = Invoke-RestMethod -Uri $healthUri -TimeoutSec 12
    if ($h.status -ne 'ready' -or $h.relay -ne $false -or $h.enrollment -ne $true) {
        throw 'Directory did not report ready, relay=false, enrollment=true. Inspect before changing anything.'
    }
    return $h
}
function Get-DirectoryStatus {
    $null = Get-ReadyHealth
    $result = Invoke-DirectorySsh 'systemctl is-active tjra-directory.service && readlink -f /opt/tjra-directory/current'
    return "Trusted HTTPS: ready / no relay / enrollment enabled" + [Environment]::NewLine + $result
}
function Get-DirectoryPins {
    $raw = Invoke-DirectorySsh ($admin + ' list')
    $pins = @($raw -split '\r?\n' | Where-Object { $_ -ne '' })
    if (@($pins | Where-Object { $_ -cnotmatch '^[A-F0-9]{64}$' }).Count -ne 0) {
        throw 'Unexpected registration list output.'
    }
    return $pins
}

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
$form = New-Object Windows.Forms.Form
$form.Text = 'TJ.RemoteAccess Directory Manager - Preview'
$form.StartPosition = 'CenterScreen'
$form.AutoScaleMode = 'Dpi'
$form.MinimumSize = New-Object Drawing.Size(720, 440)
$form.Size = New-Object Drawing.Size(900, 610)
$form.Font = New-Object Drawing.Font('Segoe UI', 10)
$layout = New-Object Windows.Forms.TableLayoutPanel
$layout.Dock = 'Fill'
$layout.Padding = New-Object Windows.Forms.Padding(12)
$layout.ColumnCount = 1
$layout.RowCount = 4
[void]$layout.RowStyles.Add((New-Object Windows.Forms.RowStyle('AutoSize')))
[void]$layout.RowStyles.Add((New-Object Windows.Forms.RowStyle('AutoSize')))
[void]$layout.RowStyles.Add((New-Object Windows.Forms.RowStyle('Percent', 100)))
[void]$layout.RowStyles.Add((New-Object Windows.Forms.RowStyle('AutoSize')))
$heading = New-Object Windows.Forms.Label
$heading.AutoSize = $true
$heading.Text = "SSH: $SshTarget  |  HTTPS: $($uri.AbsoluteUri)" + [Environment]::NewLine +
    'Existing SSH access only. No firewall, certificate or service policy changes.'
$bar = New-Object Windows.Forms.FlowLayoutPanel
$bar.Dock = 'Fill'
$bar.AutoSize = $true
$bar.WrapContents = $true
$output = New-Object Windows.Forms.TextBox
$output.Dock = 'Fill'
$output.Multiline = $true
$output.ReadOnly = $true
$output.ScrollBars = 'Both'
$output.WordWrap = $false
$output.Font = New-Object Drawing.Font('Consolas', 10)
$status = New-Object Windows.Forms.Label
$status.AutoSize = $true
$status.Text = 'Ready to check. Review all output before sharing.'
$layout.Controls.Add($heading, 0, 0)
$layout.Controls.Add($bar, 0, 1)
$layout.Controls.Add($output, 0, 2)
$layout.Controls.Add($status, 0, 3)
$form.Controls.Add($layout)

function Confirm-Operation([string]$Text) {
    return [Windows.Forms.MessageBox]::Show($form, $Text, 'Confirm Directory operation',
        [Windows.Forms.MessageBoxButtons]::YesNo, [Windows.Forms.MessageBoxIcon]::Warning,
        [Windows.Forms.MessageBoxDefaultButton]::Button2) -eq [Windows.Forms.DialogResult]::Yes
}
function Invoke-UiOperation([string]$Name, [scriptblock]$Action) {
    $bar.Enabled = $false
    $status.Text = $Name + '...'
    $form.Refresh()
    try {
        & $Action
        $status.Text = $Name + ' completed. Review result.'
    }
    catch {
        $status.Text = $Name + ' failed.'
        [void][Windows.Forms.MessageBox]::Show($form, $_.Exception.Message,
            'Directory operation failed', 'OK', 'Warning')
    }
    finally { $bar.Enabled = $true }
}
function Show-OneTimeCode([string]$Code) {
    $d = New-Object Windows.Forms.Form
    $d.Text = 'One-time Server registration code'
    $d.StartPosition = 'CenterParent'
    $d.Size = New-Object Drawing.Size(580, 220)
    $d.FormBorderStyle = 'FixedDialog'
    $d.MaximizeBox = $false
    $d.MinimizeBox = $false
    $panel = New-Object Windows.Forms.FlowLayoutPanel
    $panel.Dock = 'Fill'
    $panel.FlowDirection = 'TopDown'
    $panel.Padding = New-Object Windows.Forms.Padding(12)
    $panel.WrapContents = $false
    $note = New-Object Windows.Forms.Label
    $note.AutoSize = $true
    $note.Text = 'Valid for 30 minutes. Share only with the intended Server operator.' +
        [Environment]::NewLine + 'Not a remote-access password. Do not log this code.'
    $secret = New-Object Windows.Forms.TextBox
    $secret.Width = 515
    $secret.ReadOnly = $true
    $secret.Text = $Code
    $copy = New-Object Windows.Forms.Button
    $copy.Text = 'Copy code'
    $copy.AutoSize = $true
    $copy.Add_Click({ try { [Windows.Forms.Clipboard]::SetText($secret.Text) }
        catch { [void][Windows.Forms.MessageBox]::Show($d, 'Clipboard is busy.') } })
    $panel.Controls.Add($note)
    $panel.Controls.Add($secret)
    $panel.Controls.Add($copy)
    $d.Controls.Add($panel)
    try { [void]$d.ShowDialog($form) }
    finally { $secret.Clear(); $d.Dispose() }
}
function Read-Pin {
    $d = New-Object Windows.Forms.Form
    $d.Text = 'Revoke dynamic registration'
    $d.StartPosition = 'CenterParent'
    $d.Size = New-Object Drawing.Size(620, 190)
    $d.FormBorderStyle = 'FixedDialog'
    $panel = New-Object Windows.Forms.FlowLayoutPanel
    $panel.Dock = 'Fill'
    $panel.FlowDirection = 'TopDown'
    $panel.Padding = New-Object Windows.Forms.Padding(12)
    $panel.WrapContents = $false
    $label = New-Object Windows.Forms.Label
    $label.AutoSize = $true
    $label.Text = 'Paste the exact full SHA-256 pin from the dynamic registration list.'
    $input = New-Object Windows.Forms.TextBox
    $input.Width = 565
    $input.MaxLength = 64
    $ok = New-Object Windows.Forms.Button
    $ok.Text = 'Review revoke'
    $ok.AutoSize = $true
    $ok.DialogResult = 'OK'
    $panel.Controls.Add($label)
    $panel.Controls.Add($input)
    $panel.Controls.Add($ok)
    $d.Controls.Add($panel)
    $d.AcceptButton = $ok
    try {
        if ($d.ShowDialog($form) -ne [Windows.Forms.DialogResult]::OK) { return $null }
        $pin = $input.Text.Trim().ToUpperInvariant()
        if ($pin -cnotmatch '^[A-F0-9]{64}$') { throw 'Full 64-character SHA-256 pin required.' }
        return $pin
    }
    finally { $d.Dispose() }
}
function Add-ManagerButton([string]$Name, [scriptblock]$Action) {
    $b = New-Object Windows.Forms.Button
    $b.Text = $Name
    $b.AutoSize = $true
    $b.Add_Click($Action)
    $bar.Controls.Add($b)
}
Add-ManagerButton 'Check status' {
    Invoke-UiOperation 'Status' { $output.Text = Get-DirectoryStatus }
}
Add-ManagerButton 'Registered Servers' {
    Invoke-UiOperation 'List' {
        $pins = @(Get-DirectoryPins)
        $output.Text = "Dynamic pins: $($pins.Count)" + [Environment]::NewLine +
            ($pins -join [Environment]::NewLine)
    }
}
Add-ManagerButton 'Issue code' {
    if (-not (Confirm-Operation 'Issue one registration code valid for 30 minutes?')) { return }
    Invoke-UiOperation 'Issue code' {
        $null = Get-ReadyHealth
        $code = (Invoke-DirectorySsh ($admin + ' issue')).Trim()
        if ($code -cnotmatch '^[A-F0-9]{32}$') { throw 'Unexpected response; code not displayed.' }
        Show-OneTimeCode $code
        $code = $null
    }
}
Add-ManagerButton 'Revoke registration' {
    Invoke-UiOperation 'Revoke' {
        $pin = Read-Pin
        if ($null -eq $pin) { return }
        $pins = @(Get-DirectoryPins)
        if ($pin -cnotin $pins) { throw 'Pin is not in the dynamic list.' }
        if (-not (Confirm-Operation ("Revoke dynamic registration? Existing direct sessions are not forcibly closed." +
            [Environment]::NewLine + $pin + [Environment]::NewLine +
            'Static allowlist entries must be managed separately.'))) { return }
        $output.Text = Invoke-DirectorySsh ($admin + ' revoke ' + $pin)
    }
}
Add-ManagerButton 'Recent logs' {
    Invoke-UiOperation 'Logs' {
        $output.Text = Invoke-DirectorySsh 'sudo -n journalctl --unit=tjra-directory.service --lines=80 --no-pager'
    }
}
Add-ManagerButton 'Restart Directory' {
    if (-not (Confirm-Operation 'Restart the Directory during an approved maintenance window? Online leases need to re-register.')) { return }
    Invoke-UiOperation 'Restart' {
        $null = Get-ReadyHealth
        $null = Invoke-DirectorySsh 'sudo -n systemctl restart tjra-directory.service'
        $ready = $false
        for ($i=0; $i -lt 10; $i++) {
            try { $null = Get-ReadyHealth; $ready = $true; break }
            catch { Start-Sleep -Seconds 2 }
        }
        if (-not $ready) { throw 'Restart requested but external HTTPS health is not ready. Inspect recent logs.' }
        $output.Text = Get-DirectoryStatus
    }
}
Add-ManagerButton 'Directory packages' {
    Start-Process 'https://github.com/jjj0214/TJ.RemoteAccess/actions/workflows/id-directory.yml'
}
Add-ManagerButton 'Copy visible result' {
    if ($output.TextLength -gt 0 -and (Confirm-Operation 'Copy visible diagnostic output? Review private IPs and paths before sharing.')) {
        try { [Windows.Forms.Clipboard]::SetText($output.Text) }
        catch { [void][Windows.Forms.MessageBox]::Show($form, 'Clipboard is busy.') }
    }
}
try { [void]$form.ShowDialog() }
finally { $form.Dispose() }
