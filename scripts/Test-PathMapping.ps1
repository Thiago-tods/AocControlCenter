<#
.SYNOPSIS
  Fails if the project's own DLLs or PDBs in a folder still contain the absolute folder the repository was built from.
.DESCRIPTION
  Directory.Build.props maps the repository root to /_/ (compiler PathMap) so source paths and PDB paths are not machine-specific.
  This check reads the files only (byte search; nothing is changed). DLL debug directories hold the full path as one string, so the
  whole root is searched in UTF-8 and UTF-16. Portable PDBs store a path as separate parts, so the name of the root's parent
  folder is searched as a heuristic. A clean result is evidence, not proof;
  scripts/Test-PathMapping.ps1 is called by Build-Release.ps1 on the publish folder.
.PARAMETER Folder  Folder to scan (recursively) for AocControlCenter*.dll, AocControlCenter*.pdb and AocControlCenter.exe.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path.TrimEnd('\')
$parent = Split-Path (Split-Path $root -Parent) -Leaf
$latin1 = [Text.Encoding]::GetEncoding(28591)
$needles = @($root, $root.Replace('\', '/'))
$bad = New-Object System.Collections.Generic.List[string]
$files = Get-ChildItem $Folder -Recurse -File | Where-Object { $_.Name -like 'AocControlCenter*' -and $_.Extension -in '.dll', '.pdb', '.exe' }
foreach ($f in $files) {
    $bytes = [IO.File]::ReadAllBytes($f.FullName)
    $text8 = $latin1.GetString($bytes)
    $text16 = [Text.Encoding]::Unicode.GetString($bytes)
    foreach ($n in $needles) {
        if ($text8.IndexOf($n, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or $text16.IndexOf($n, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $bad.Add("$($f.Name): contains the repository root '$n'") }
    }
    if ($f.Extension -eq '.pdb' -and $parent -and $text8.IndexOf($parent, [StringComparison]::Ordinal) -ge 0) { $bad.Add("$($f.Name): contains the root's parent folder name '$parent'") }
}
Write-Host ("Path-mapping check: {0} file(s) scanned in {1}" -f @($files).Count, $Folder)
if ($bad.Count -gt 0) { $bad | ForEach-Object { Write-Host "  FAIL $_" -ForegroundColor Red }; exit 1 }
Write-Host '  OK: no absolute repository path found.' -ForegroundColor Green
exit 0
