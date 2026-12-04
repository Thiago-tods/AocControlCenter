<#
.SYNOPSIS
  Repeatable release build: restore, clean Release build, tests, self-contained publish, package self-check, portable zip,
  installer, release manifest and SHA-256 checksums. Output: artifacts\release.
.DESCRIPTION
  Never touches monitors or display settings: tests use fakes, the physical-hardware tests stay opt-in (not run here), and the
  self-check only loads assemblies. Does not sign, upload, commit or publish anything.
.PARAMETER SkipTests   Skip 'dotnet test' (only for quick packaging reruns; the release process requires the tests).
.PARAMETER SkipInstaller  Skip the Inno Setup step (for machines without Inno Setup).
#>
[CmdletBinding()]
param([switch]$SkipTests, [switch]$SkipInstaller)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
Set-Location $root

$props = [xml](Get-Content (Join-Path $root 'Directory.Build.props'))
$version = ($props.Project.PropertyGroup.Version | Select-Object -First 1).Trim()
$numeric = ($props.Project.PropertyGroup.FileVersion | Select-Object -First 1).Trim()
Write-Host "== AOC Control Center $version (win-x64)" -ForegroundColor Cyan

$art = Join-Path $root 'artifacts'
$publish = Join-Path $art 'publish'
$installerDir = Join-Path $art 'installer'
$release = Join-Path $art 'release'
foreach ($d in $publish, $installerDir, $release) { if (Test-Path $d) { Remove-Item $d -Recurse -Force } ; New-Item -ItemType Directory -Force $d | Out-Null }

function Invoke-Step([string]$name, [scriptblock]$body) {
    Write-Host "-- $name" -ForegroundColor Yellow
    & $body
    if ($LASTEXITCODE -ne 0) { throw "$name failed with exit code $LASTEXITCODE" }
}

Invoke-Step 'restore' { dotnet restore }
Invoke-Step 'Debug build' { dotnet build --no-restore }
Invoke-Step 'Release build (non-incremental)' { dotnet build -c Release --no-restore --no-incremental }
if (-not $SkipTests) { Invoke-Step 'tests (Release)' { dotnet test -c Release --no-build } }
Invoke-Step 'publish (self-contained, win-x64)' { dotnet publish src/AocControlCenter.App/AocControlCenter.App.csproj -c Release -r win-x64 --self-contained true -o $publish }

# License files travel inside the publish folder, so the installer and the portable zip both carry them.
$licenseText = Get-Content (Join-Path $root 'LICENSE') -Raw
if ($licenseText -notmatch 'Permission is hereby granted' -or $licenseText -cmatch '\[COPYRIGHT HOLDER|NOT CONFIRMED') { throw 'LICENSE is missing the MIT text or still has the copyright-holder placeholder.' }
Copy-Item (Join-Path $root 'LICENSE') $publish
Copy-Item (Join-Path $root 'THIRD_PARTY_NOTICES.md') $publish
$coreLib = Join-Path $publish 'System.Private.CoreLib.dll'
$runtimeVersion = ((Get-Item $coreLib).VersionInfo.ProductVersion -split '[+-]')[0]
$pack = Join-Path $env:USERPROFILE ".nuget\packages\microsoft.netcore.app.runtime.win-x64\$runtimeVersion"
if (-not (Test-Path (Join-Path $pack 'THIRD-PARTY-NOTICES.TXT'))) { throw "The .NET runtime notice files were not found in $pack" }
$dotnetLic = Join-Path $publish 'licenses\dotnet-runtime'
New-Item -ItemType Directory -Force $dotnetLic | Out-Null
Copy-Item (Join-Path $pack 'LICENSE.TXT') $dotnetLic
Copy-Item (Join-Path $pack 'THIRD-PARTY-NOTICES.TXT') $dotnetLic
Write-Host "   license files added (.NET runtime $runtimeVersion notices)"

# The package-level THIRD-PARTY-NOTICES.TXT of the Microsoft.Extensions 11.0.0 packages differs from the runtime's, so it ships too.
# All seven packages must carry the identical file; otherwise stop rather than ship an arbitrary one.
$extPackages = 'microsoft.extensions.dependencyinjection', 'microsoft.extensions.dependencyinjection.abstractions', 'microsoft.extensions.logging', 'microsoft.extensions.logging.abstractions', 'microsoft.extensions.options', 'microsoft.extensions.primitives', 'system.diagnostics.diagnosticsource'
$extFiles = foreach ($k in $extPackages) { Join-Path $env:USERPROFILE ".nuget\packages\$k\11.0.0\THIRD-PARTY-NOTICES.TXT" }
foreach ($f in $extFiles) { if (-not (Test-Path $f)) { throw "Package notice file not found: $f" } }
if (@($extFiles | ForEach-Object { (Get-FileHash $_ -Algorithm SHA256).Hash } | Select-Object -Unique).Count -ne 1) { throw 'The Microsoft.Extensions package notice files are not identical.' }
$extLic = Join-Path $publish 'licenses\microsoft-extensions'
New-Item -ItemType Directory -Force $extLic | Out-Null
Copy-Item $extFiles[0] $extLic
Write-Host "   Microsoft.Extensions package notices added"

# Directory.Build.props maps the repository root to /_/ (PathMap). Fail the release if any of our DLLs or PDBs still carries the absolute build folder.
& (Join-Path $PSScriptRoot 'Test-PathMapping.ps1') -Folder $publish
if ($LASTEXITCODE -ne 0) { throw 'The published assemblies or PDBs still contain the absolute repository path (check PathMap in Directory.Build.props).' }

# Package self-check: loads assemblies, builds the service graph, reads both languages. No monitor, display or profile file is touched.
$checkData = Join-Path ([IO.Path]::GetTempPath()) ('aoc-selfcheck-' + [guid]::NewGuid().ToString('N'))
$checkReport = Join-Path $checkData 'report.json'
$env:AOC_CONTROL_CENTER_DATA = Join-Path $checkData 'data'
$p = Start-Process (Join-Path $publish 'AocControlCenter.exe') -ArgumentList '--self-check', "`"$checkReport`"" -Wait -PassThru
Remove-Item Env:\AOC_CONTROL_CENTER_DATA
if ($p.ExitCode -ne 0) { throw "Package self-check failed (exit $($p.ExitCode)). See $checkReport" }
Write-Host "   self-check passed"

$setupName = "AOCControlCenter-$version-win-x64-setup.exe"
$zipName = "AOCControlCenter-$version-win-x64-portable.zip"

# Portable build: the same publish folder, zipped under one top-level folder.
$stage = Join-Path $art "stage\AOCControlCenter-$version"
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item "$publish\*" $stage -Recurse
Copy-Item (Join-Path $root 'docs\PORTABLE.txt') $stage
# Windows PowerShell 5.1 Compress-Archive writes backslash entry names, which many non-Windows tools mishandle.
# Write the archive with ZipArchive instead, so every entry name uses forward slashes (no directory entries).
Add-Type -AssemblyName System.IO.Compression
$zipPath = Join-Path $release $zipName
$stageRoot = (Split-Path $stage -Parent) + '\'
$zipStream = [IO.File]::Create($zipPath)
$zipArchive = New-Object IO.Compression.ZipArchive($zipStream, [IO.Compression.ZipArchiveMode]::Create)
foreach ($file in (Get-ChildItem $stage -Recurse -File | Sort-Object FullName)) {
    $entry = $zipArchive.CreateEntry($file.FullName.Substring($stageRoot.Length).Replace('\', '/'), [IO.Compression.CompressionLevel]::Optimal)
    $entry.LastWriteTime = $file.LastWriteTime
    $entryStream = $entry.Open(); $inStream = [IO.File]::OpenRead($file.FullName); $inStream.CopyTo($entryStream); $inStream.Dispose(); $entryStream.Dispose()
}
$zipArchive.Dispose(); $zipStream.Dispose()
Remove-Item (Join-Path $art 'stage') -Recurse -Force

if (-not $SkipInstaller) {
    $iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) was not found. Install it or pass -SkipInstaller.' }
    Invoke-Step 'installer (Inno Setup)' { & $iscc "/DAppVersion=$version" "/DAppVersionNumeric=$numeric" "/DSourceDir=$publish" "/DOutputDir=$installerDir" (Join-Path $root 'installer\AocControlCenter.iss') }
    Copy-Item (Join-Path $installerDir $setupName) $release
}

# Documentation, notes, hardware report.
$docs = Join-Path $release 'docs'
New-Item -ItemType Directory -Force $docs | Out-Null
foreach ($f in 'USER_GUIDE.md', 'INSTALLATION.md', 'TROUBLESHOOTING.md', 'HARDWARE_COMPATIBILITY.md', 'RELEASE_PROCESS.md', 'SECURITY.md') { Copy-Item (Join-Path $root "docs\$f") $docs }
Copy-Item (Join-Path $root "release-notes\v$version.md") (Join-Path $release 'RELEASE_NOTES.md')
Copy-Item (Join-Path $root 'CHANGELOG.md') $release
Copy-Item (Join-Path $root 'LICENSE') $release
Copy-Item (Join-Path $root 'THIRD_PARTY_NOTICES.md') $release

# Checksums and manifest.
$artifacts = Get-ChildItem $release -File | Where-Object { $_.Name -in $setupName, $zipName }
$entries = foreach ($f in $artifacts) {
    [ordered]@{ name = $f.Name; sha256 = (Get-FileHash $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant(); size = $f.Length; kind = $(if ($f.Name -like '*setup.exe') { 'installer' } else { 'portable' }) }
}
($entries | ForEach-Object { "$($_.sha256)  $($_.name)" }) | Set-Content (Join-Path $release 'SHA256SUMS.txt') -Encoding ascii
$hw = Get-Content (Join-Path $root 'docs\hardware-status.json') -Raw | ConvertFrom-Json
$manifest = [ordered]@{
    schemaVersion = 1; product = 'AOC Control Center'; version = $version; builtUtc = (Get-Date).ToUniversalTime().ToString('o')
    runtimeIdentifier = 'win-x64'; framework = 'net10.0'; artifacts = @($entries)
    dataSchemas = [ordered]@{ profiles = 1; automation = 1 }
    hardware = [ordered]@{ monitor = $hw.monitor; verified = @($hw.verified); implementedNotVerified = @($hw.implementedNotVerified); limitations = @($hw.limitations) }
    codeSigned = $false
}
$manifest | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $release 'release-manifest.json') -Encoding utf8

Write-Host "== Release artifacts in $release" -ForegroundColor Green
Get-ChildItem $release -File | ForEach-Object { '{0,-52} {1,12:N0} bytes' -f $_.Name, $_.Length }
