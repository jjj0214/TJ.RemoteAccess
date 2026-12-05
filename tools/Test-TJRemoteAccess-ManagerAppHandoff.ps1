# SPDX-License-Identifier: GPL-2.0-or-later
# Hosted Windows CI only. Start exact freshly published Manager. No SSH,
# remote Directory mutation or installed user program is involved.
param([Parameter(Mandatory)][string]$Executable,[Parameter(Mandatory)][string]$Version)
$ErrorActionPreference='Stop'
$exe=(Resolve-Path -LiteralPath $Executable).Path
if ([IO.Path]::GetFileName($exe) -ne 'TJ.RemoteAccess.DirectoryManager.exe' -or
    $Version -notmatch '^0\.5\.[0-9]+$') { throw 'Unexpected handoff fixture' }
function Test-Handoff([bool]$Activate) {
    $nonce=[Guid]::NewGuid().ToString('N')
    $prefix="Local\TJRA.ManagerAppHandoff.$nonce"
    $ready=[Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::ManualReset,"$prefix.Ready")
    $commit=[Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::ManualReset,"$prefix.Commit")
    $abort=[Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::ManualReset,"$prefix.Abort")
    $p=$null
    try {
        $p=Start-Process -FilePath $exe -ArgumentList @('--update-handoff',$nonce,$Version) -PassThru
        if (-not $ready.WaitOne(45000)) { throw 'Manager did not show its pending window' }
        $p.Refresh()
        if ($p.HasExited) { throw "Manager exited before commit/abort: $($p.ExitCode)" }
        if ($Activate) {
            [void]$commit.Set()
            # Successful handoff remains running until explicitly closed.
            Start-Sleep -Milliseconds 1200
            $p.Refresh()
            if ($p.HasExited -or -not $p.CloseMainWindow()) { throw 'Activated Manager window is unavailable' }
            if (-not $p.WaitForExit(15000) -or $p.ExitCode -ne 0) { throw 'Activated Manager did not close normally' }
            Write-Host 'MANAGER_APP_HANDOFF_COMMIT=PASS'
        } else {
            [void]$abort.Set()
            if (-not $p.WaitForExit(15000) -or $p.ExitCode -ne 3) { throw 'Aborted Manager did not exit with the expected code' }
            Write-Host 'MANAGER_APP_HANDOFF_ABORT=PASS'
        }
    } finally {
        [void]$abort.Set()
        if ($p) {
            if (-not $p.HasExited -and -not $p.WaitForExit(5000)) {
                # Only the process explicitly created by this CI fixture.
                $p.Kill()
                [void]$p.WaitForExit(5000)
            }
            $p.Dispose()
        }
        $abort.Dispose();$commit.Dispose();$ready.Dispose()
    }
}
# A request without the caller-created events must never start the UI.
$p=Start-Process -FilePath $exe -ArgumentList @('--update-handoff',[Guid]::NewGuid().ToString('N'),$Version) -PassThru
try {
    if (-not $p.WaitForExit(15000) -or $p.ExitCode -ne 3) { throw 'Missing handoff events were accepted' }
} finally {
    if (-not $p.HasExited) {$p.Kill();[void]$p.WaitForExit(5000)}
    $p.Dispose()
}
Test-Handoff $false
Test-Handoff $true
