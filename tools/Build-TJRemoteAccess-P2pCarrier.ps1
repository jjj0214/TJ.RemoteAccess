#Requires -Version 5.1
# Common source-corresponding P2P carrier gate for both Windows installers.
# Build in a fresh isolated directory; never run Go changes in tracked source.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidateSet('Compact','Service')][string]$Kind,
    [Parameter(Mandatory=$true)][string[]]$DestinationDirectories,
    [Parameter(Mandatory=$true)][string]$SourceArchive,
    [Parameter(Mandatory=$true)][string]$TestResultsDirectory
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -ge 7) {
    $PSNativeCommandArgumentPassing = 'Standard'
}
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
. (Join-Path $PSScriptRoot 'Get-TJRemoteAccessFileSha256.ps1')
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Require-File([string]$path) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Required file missing: $path"
    }
}
function Run-Checked([string]$label,[string]$executable,[string[]]$arguments) {
    if ($null -eq $arguments -or $arguments.Count -eq 0) {
        throw "Missing process arguments for $label"
    }
    Write-Host "[run] $label"
    Write-Host ("[argv] " + $executable + " [" + ($arguments -join "] [") + "]")
    # Preserve each command-line token exactly; avoid MSBuild MSB1008 on hosted runners.
    if ($PSVersionTable.PSVersion.Major -ge 7) {
        $startInfo = [System.Diagnostics.ProcessStartInfo]::new($executable)
        $startInfo.UseShellExecute = $false
        # Push-Location changes the PowerShell provider location, not necessarily
        # the .NET process CWD. Go must resolve the isolated copied go.mod.
        $startInfo.WorkingDirectory = (Get-Location).ProviderPath
        foreach ($argument in $arguments) {
            if ([string]::IsNullOrWhiteSpace($argument)) { throw "Empty argument for $label" }
            [void]$startInfo.ArgumentList.Add([string]$argument)
        }
        $process = [System.Diagnostics.Process]::Start($startInfo)
        if ($null -eq $process) { throw "Cannot start $label" }
        try {
            $process.WaitForExit()
            $exitCode = $process.ExitCode
        } finally {
            $process.Dispose()
        }
    } else {
        & $executable @arguments
        $exitCode = $LASTEXITCODE
    }
    if ($exitCode -ne 0) { throw "$label failed: exit=$exitCode" }
}

Write-Host '[P2P] Resolve, test, vendor and build the direct-only carrier...'
# Never run go mod tidy in the tracked checkout. The exact dependency graph,
# checksums and vendored source/third-party licenses accompany the package.
$batch = [guid]::NewGuid().ToString('N')
$p2pBuild = Join-Path $root ('out\p2p-carrier-build\' + $batch)
[IO.Directory]::CreateDirectory($p2pBuild) | Out-Null
foreach ($name in @('go.mod','p2p_sidecar.go','p2p_transport_probe_test.go')) {
    $file = Join-Path $PSScriptRoot $name
    Require-File $file
    Copy-Item -LiteralPath $file -Destination $p2pBuild
}
if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'go.sum')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'go.sum') -Destination $p2pBuild
}
$p2pExe = Join-Path $p2pBuild 'TJ.RemoteAccess.P2p.exe'
$p2pSources = [IO.Path]::GetFullPath($SourceArchive)
$p2pTestResults = [IO.Path]::GetFullPath($TestResultsDirectory)
$trxName = "$Kind-p2p.trx".ToLowerInvariant()
[IO.Directory]::CreateDirectory($p2pTestResults) | Out-Null
if (Test-Path -LiteralPath (Join-Path $p2pTestResults $trxName)) {
    Remove-Item -LiteralPath (Join-Path $p2pTestResults $trxName) -Force
}
if (Test-Path -LiteralPath $p2pSources) { throw 'P2P source archive already exists; refusing overwrite.' }
foreach ($destination in $DestinationDirectories) {
    if (-not (Test-Path -LiteralPath $destination -PathType Container) -or
        (Test-Path -LiteralPath (Join-Path $destination 'TJ.RemoteAccess.P2p.exe'))) {
        throw 'Missing or nonempty P2P destination.'
    }
}
$priorGo = @{}
foreach ($name in @('GOOS','GOARCH','CGO_ENABLED','GOWORK','GOPROXY','GOSUMDB','GONOSUMDB','GOPRIVATE','GONOPROXY','GOFLAGS','GOINSECURE','GOENV')) {
    $priorGo[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
}
Push-Location -LiteralPath $p2pBuild
try {
    $env:GOOS = 'windows'; $env:GOARCH = 'amd64'; $env:CGO_ENABLED = '0'
    $env:GOWORK = 'off'; $env:GOPROXY = 'https://proxy.golang.org'
    $env:GOSUMDB = 'sum.golang.org'; $env:GONOSUMDB = ''; $env:GOPRIVATE = ''
    $env:GONOPROXY = ''; $env:GOFLAGS = ''; $env:GOINSECURE = ''; $env:GOENV = 'off'
    $modulePath = & go env GOMOD
    if ($LASTEXITCODE -ne 0 -or [IO.Path]::GetFullPath([string]$modulePath) -ne (Join-Path $p2pBuild 'go.mod')) {
        throw 'Go module isolation failed: expected copied go.mod'
    }
    Run-Checked 'Resolve Pion module graph' 'go' @('mod','tidy')
    Run-Checked 'Verify Go module checksums' 'go' @('mod','verify')
    Run-Checked 'Vendor complete P2P dependencies' 'go' @('mod','vendor')
    Run-Checked 'Test actual P2P carrier (local ICE only)' 'go' @('test','-mod=vendor','-count=3','-timeout=120s','.')
    Run-Checked 'Build direct-only P2P executable' 'go' @('build','-mod=vendor','-trimpath','-buildvcs=false','-o',$p2pExe,'.')
    Require-File $p2pExe
    Require-File (Join-Path $p2pBuild 'go.sum')
    $p2pTestProject = Join-Path $root 'tests\TJ.RemoteAccess.P2p.Tests.csproj'
    Require-File $p2pTestProject
    $p2pTestObj = (Join-Path $root ('out\p2p-carrier-test-obj\' + $batch)).Replace('\','/') + '/'
    $p2pTestBin = (Join-Path $root ('out\p2p-carrier-test-bin\' + $batch)).Replace('\','/') + '/'
    $p2pTestOptions = @('-p:TjraIdTargetFramework=net10.0', "-p:P2pCarrierPath=$p2pExe",
        "-p:BaseIntermediateOutputPath=$p2pTestObj", "-p:MSBuildProjectExtensionsPath=$p2pTestObj",
        "-p:BaseOutputPath=$p2pTestBin")
    Run-Checked 'Isolated .NET 10 P2P test restore' 'dotnet' (
        @('restore', $p2pTestProject, '--force', '--nologo') + $p2pTestOptions)
    Run-Checked 'Actual P2P subprocess + HTTPS rendezvous + STUN + pinned TLS integration' 'dotnet' (
        @('test', $p2pTestProject, '-c', 'Release', '--nologo', '--no-restore',
          '--logger', ('trx;LogFileName=' + $trxName), '--results-directory', $p2pTestResults) + $p2pTestOptions)
    Require-File (Join-Path $p2pTestResults $trxName)
    [xml]$p2pTestReport = Get-Content -LiteralPath (Join-Path $p2pTestResults $trxName) -Raw
    $p2pCounters = $p2pTestReport.TestRun.ResultSummary.Counters
    if ([int]$p2pCounters.total -lt 5 -or [int]$p2pCounters.passed -ne [int]$p2pCounters.total) {
        throw 'Real P2P integration did not execute and pass all expected tests.'
    }
    $modules = & go list -mod=readonly -m -json all
    if ($LASTEXITCODE -ne 0) { throw 'P2P module identity query failed.' }
    [IO.File]::WriteAllLines((Join-Path $p2pBuild 'module-identity.json'),[string[]]$modules)
    $buildInfo = & go version -m $p2pExe
    if ($LASTEXITCODE -ne 0) { throw 'P2P binary module provenance missing.' }
    [IO.File]::WriteAllLines((Join-Path $p2pBuild 'binary-build-info.txt'),[string[]]$buildInfo)
    $carrierHash = Get-TJRemoteAccessFileSha256 -LiteralPath $p2pExe
    foreach ($destination in $DestinationDirectories) {
        Copy-Item -LiteralPath $p2pExe -Destination $destination
        if ((Get-TJRemoteAccessFileSha256 -LiteralPath (Join-Path $destination 'TJ.RemoteAccess.P2p.exe')) -ne $carrierHash) {
            throw 'P2P carrier copy hash mismatch.'
        }
    }
    Remove-Item -LiteralPath $p2pExe
    [IO.Compression.ZipFile]::CreateFromDirectory($p2pBuild,$p2pSources)
    Require-File $p2pSources
} finally {
    Pop-Location
    foreach ($name in $priorGo.Keys) {
        [Environment]::SetEnvironmentVariable($name,$priorGo[$name],'Process')
    }
}
