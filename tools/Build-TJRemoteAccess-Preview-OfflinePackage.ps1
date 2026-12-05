#Requires -Version 5.1
<#
.SYNOPSIS
  Build a SHA-256-manifested, unsigned, offline, self-contained win-x64 Preview ZIP.
.DESCRIPTION
  Release engineering input only. No public release, signing, service installation,
  firewall change, registry change or TightVNC modification.
#>
[CmdletBinding()]
param(
    [ValidatePattern('^[A-Za-z0-9.+-]{1,40}$')]
    [string]$Version = '0.5.13-preview',
    [switch]$SkipBuild
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Get-TJRemoteAccessFileSha256.ps1')
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$changes = @(& git -C $root status --porcelain --untracked-files=normal)
if ($LASTEXITCODE -ne 0 -or @($changes | Where-Object { $_ }).Count -ne 0) {
    throw 'Source tree is dirty or Git status failed; commit verified source before packaging.'
}
# Source archive must match this exact committed revision.
$publish = Join-Path $root 'out\preview-publish'
$packageDir = Join-Path $root 'out\packages'
$components = @('Server','Viewer','Setup')
if (-not $SkipBuild) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (
        Join-Path $PSScriptRoot 'Install-TJRemoteAccess-Preview.ps1'
    ) -Mode Both -BuildOnly
    if ($LASTEXITCODE -ne 0) {
        throw "Preview self-contained publish failed: $LASTEXITCODE"
    }
}
foreach ($component in $components) {
    $exe = Join-Path (Join-Path $publish $component) ("TJ.RemoteAccess.$component.exe")
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
        throw "Build-only output missing: $exe"
    }
}
New-Item -ItemType Directory -Path $packageDir -Force | Out-Null
$zip = Join-Path $packageDir "TJ.RemoteAccess-$Version-win-x64.zip"
if (Test-Path -LiteralPath $zip) {
    throw "An artifact with this version already exists. No overwrite: $zip"
}
$batch = [guid]::NewGuid().ToString('N')
$stage = Join-Path $packageDir ('.package-stage-' + $batch)
try {
    New-Item -ItemType Directory -Path $stage -Force | Out-Null
    foreach ($component in $components) {
        Copy-Item -LiteralPath (Join-Path $publish $component) -Destination (
            Join-Path $stage $component
        ) -Recurse -ErrorAction Stop
    }
    Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (
        Join-Path $stage 'LICENSE'
    )
    foreach ($script in @('Install-TJRemoteAccess-Preview-Offline.ps1',
                          'Uninstall-TJRemoteAccess-Preview.ps1',
                          'Test-TJRemoteAccess-Preview.ps1',
                          'Measure-TJRemoteAccess-Preview.ps1',
                          'Set-TJRemoteAccess-Preview-Startup.ps1',
                           'Get-TJRemoteAccessFileSha256.ps1')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $script) -Destination (
            Join-Path $stage $script
        ) -ErrorAction Stop
    }
    $commit = (& git -C $root rev-parse HEAD)
    if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-fA-F]{40}$') {
        throw 'Unable to establish exact local source revision.'
    }
    $sourceArchive = Join-Path $stage 'source.zip'
    & git -C $root archive --format=zip "--output=$sourceArchive" HEAD
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $sourceArchive -PathType Leaf)) {
        throw 'Unable to include corresponding GPL source snapshot.'
    }
    $fileRows = @(
        Get-ChildItem -LiteralPath $stage -File -Recurse | Sort-Object FullName |
            ForEach-Object {
                $relative = $_.FullName.Substring($stage.Length + 1).Replace('\', '/')
                [pscustomobject]@{
                    Path = $relative
                    Bytes = [long]$_.Length
                    Sha256 = Get-TJRemoteAccessFileSha256 -LiteralPath $_.FullName
                }
            }
    )
    $manifest = [pscustomobject]@{
        SchemaVersion = 1
        Artifact = 'TJ.RemoteAccess.Offline.Preview'
        Version = $Version
        SourceRevision = $commit.ToLowerInvariant()
        RuntimeIdentifier = 'win-x64'
        Unsigned = $true
        RequiresUserCertificatePairing = $true
        Components = $components
        Files = $fileRows
    }
    $manifestText = ConvertTo-Json -InputObject $manifest -Depth 6
    [System.IO.File]::WriteAllText((Join-Path $stage 'manifest.json'),
        $manifestText + [Environment]::NewLine,
        [System.Text.UTF8Encoding]::new($false))
    # Compress-Archive on Windows PowerShell 5.1 does NOT guarantee '/'
    # directory separators in archive FullName. The manifest ALWAYS uses '/'.
    # Build explicitly named ZipArchive entries, then verify exact names.
    Write-Host '[ZIP] Creating explicit forward-slash entry names...'
    & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (
        Join-Path $PSScriptRoot 'New-TJRemoteAccess-PreviewZip.ps1'
    ) -StageDirectory $stage -DestinationZip $zip
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $zip -PathType Leaf)) {
        throw "Offline ZIP creation failed. ExitCode=$LASTEXITCODE"
    }
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [System.IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $entryNames = [System.Collections.Generic.HashSet[string]]::new(
            [System.StringComparer]::Ordinal)
        $archiveEntries = @{}
        foreach ($entry in $archive.Entries) {
            $name = [string]$entry.FullName
            if ($name.Contains('\') -or -not $entryNames.Add($name)) {
                throw "Invalid ZIP entry name or duplicate: $name"
            }
            $archiveEntries[$name] = $entry
        }
        if (-not $entryNames.Contains('manifest.json')) {
            throw 'Archive lacks exact root manifest.json.'
        }
        if ($entryNames.Count -ne (@($fileRows).Count + 1)) {
            throw "Archive count mismatch: entries=$($entryNames.Count) manifest=$(@($fileRows).Count)"
        }
        foreach ($row in $fileRows) {
            $name = [string]$row.Path
            if (-not $entryNames.Contains($name)) {
                $found = @($entryNames | Select-Object -First 5) -join '; '
                throw "Archive missing exact manifested file: $name. Sample ZIP entries: $found"
            }
            if ([long]$archiveEntries[$name].Length -ne [long]$row.Bytes) {
                throw "Archive entry length mismatch: $name"
            }
        }
        Write-Host "[ZIP] Verified $($entryNames.Count) exact entry paths and lengths."
    } finally { $archive.Dispose() }
    $zipHash = Get-TJRemoteAccessFileSha256 -LiteralPath $zip
    $digestPath = $zip + '.sha256'
    [System.IO.File]::WriteAllText($digestPath,
        "$zipHash  $(Split-Path -Leaf $zip)" + [Environment]::NewLine,
        [System.Text.UTF8Encoding]::new($false))
    Write-Host "OFFLINE PACKAGE BUILT: $zip"
    Write-Host "SHA-256: $zipHash"
    Write-Warning 'Unsigned PREVIEW artifact: SHA-256 detects modification only when checked against a trusted source. Not a production/customer release.'
} catch {
    if (Test-Path -LiteralPath $zip) {
        Remove-Item -LiteralPath $zip -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath ($zip + '.sha256')) {
        Remove-Item -LiteralPath ($zip + '.sha256') -Force -ErrorAction SilentlyContinue
    }
    throw
} finally {
    if (Test-Path -LiteralPath $stage) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}