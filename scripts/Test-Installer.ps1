<#
.SYNOPSIS
  Installs, upgrades, refuses a downgrade, and uninstalls the built installer in an isolated folder, and checks the result.
.DESCRIPTION
  Isolation: installs per-user into a temporary folder (no administrator rights), runs the installed program only with
  --self-check against a temporary data folder, and proves that the real %LOCALAPPDATA%\AocControlCenter folder is unchanged.
  It never starts the application window, never reads or writes a monitor, and never changes display settings.
  Refuses to run if AOC Control Center is already installed, so a real installation is never replaced or removed.
#>
[CmdletBinding()]
param([string]$Setup)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$props = [xml](Get-Content (Join-Path $root 'Directory.Build.props'))
$version = ($props.Project.PropertyGroup.Version | Select-Object -First 1).Trim()
if (-not $Setup) { $Setup = Join-Path $root "artifacts\release\AOCControlCenter-$version-win-x64-setup.exe" }
if (-not (Test-Path $Setup)) { throw "Installer not found: $Setup (run scripts\Build-Release.ps1 first)" }

$appGuid = 'B7D6C0A4-5E3F-4C57-9B0E-6A1F0C100001'
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{$appGuid}_is1"
$uninstallKeyLm = "HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{$appGuid}_is1"
if ((Test-Path $uninstallKey) -or (Test-Path $uninstallKeyLm)) { throw 'AOC Control Center is already installed on this machine; the isolated validation refuses to touch it.' }

$work = Join-Path ([IO.Path]::GetTempPath()) ('aoc-install-test-' + [guid]::NewGuid().ToString('N'))
$installDir = Join-Path $work 'App'
New-Item -ItemType Directory -Force $work | Out-Null
$results = [System.Collections.Generic.List[object]]::new()
function Check([string]$name, [bool]$ok, [string]$detail = '') { $results.Add([pscustomobject]@{ Check = $name; Result = $(if ($ok) { 'PASS' } else { 'FAIL' }); Detail = $detail }) }

function Get-Fingerprint([string]$folder) {
    if (-not (Test-Path $folder)) { return '(absent)' }
    (Get-ChildItem $folder -Recurse -Force -File | Sort-Object FullName | ForEach-Object { "$($_.FullName)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" }) -join "`n"
}
$realData = Join-Path $env:LOCALAPPDATA 'AocControlCenter'
$before = Get-Fingerprint $realData

function Run-Setup([string]$exe, [string]$log) {
    $p = Start-Process $exe -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER', "/DIR=`"$installDir`"", "/LOG=`"$log`"", '/TASKS=""' -Wait -PassThru
    return $p.ExitCode
}
$startMenu = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\AOC Control Center\AOC Control Center.lnk'
$desktopLnk = Join-Path ([Environment]::GetFolderPath('Desktop')) 'AOC Control Center.lnk'
$desktopBefore = Test-Path $desktopLnk
$runValue = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).PSObject.Properties.Name -contains 'AOC Control Center'

try {
    # 1. Fresh install.
    $code = Run-Setup $Setup (Join-Path $work 'install.log')
    Check 'install exit code 0' ($code -eq 0) "exit $code"
    $exe = Join-Path $installDir 'AocControlCenter.exe'
    Check 'executable installed in the chosen folder' (Test-Path $exe) $installDir
    Check 'uninstaller installed' (Test-Path (Join-Path $installDir 'unins000.exe'))
    foreach ($lic in 'LICENSE', 'THIRD_PARTY_NOTICES.md', 'licenses\dotnet-runtime\LICENSE.TXT', 'licenses\dotnet-runtime\THIRD-PARTY-NOTICES.TXT', 'licenses\microsoft-extensions\THIRD-PARTY-NOTICES.TXT') {
        Check "license file installed: $lic" (Test-Path (Join-Path $installDir $lic))
    }
    if (Test-Path $exe) {
        $vi = (Get-Item $exe).VersionInfo
        Check 'executable version matches the release' ($vi.ProductVersion -eq $version) "ProductVersion $($vi.ProductVersion), FileVersion $($vi.FileVersion)"
        Check 'executable product name' ($vi.ProductName -eq 'AOC Control Center') $vi.ProductName
    }
    $reg = Get-ItemProperty $uninstallKey -ErrorAction SilentlyContinue
    Check 'registered per-user (no administrator rights)' ($null -ne $reg) 'HKCU uninstall key'
    Check 'registered version' ($reg.DisplayVersion -eq $version) "$($reg.DisplayVersion)"
    Check 'Start Menu shortcut created' (Test-Path $startMenu)
    Check 'desktop shortcut is optional and off by default' ((Test-Path $desktopLnk) -eq $desktopBefore)
    $runAfter = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).PSObject.Properties.Name -contains 'AOC Control Center'
    Check 'no Windows startup entry added' ($runAfter -eq $runValue)

    # 2. The installed build loads (no window, no hardware).
    $report = Join-Path $work 'selfcheck.json'
    $env:AOC_CONTROL_CENTER_DATA = Join-Path $work 'data'
    $p = Start-Process $exe -ArgumentList '--self-check', "`"$report`"" -Wait -PassThru
    Remove-Item Env:\AOC_CONTROL_CENTER_DATA
    Check 'installed build passes its self-check' ($p.ExitCode -eq 0) "exit $($p.ExitCode)"
    Check 'self-check created no data' (-not (Test-Path (Join-Path $work 'data')))

    # 3. Upgrade in place with a newer build of the same files.
    $iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
    if ($iscc) {
        $newer = '1.0.1'
        $out = Join-Path $work 'newer'
        & $iscc "/DAppVersion=$newer" '/DAppVersionNumeric=1.0.1.0' "/DSourceDir=$(Join-Path $root 'artifacts\publish')" "/DOutputDir=$out" (Join-Path $root 'installer\AocControlCenter.iss') | Out-Null
        $newerSetup = Join-Path $out "AOCControlCenter-$newer-win-x64-setup.exe"
        $code = Run-Setup $newerSetup (Join-Path $work 'upgrade.log')
        $reg = Get-ItemProperty $uninstallKey -ErrorAction SilentlyContinue
        Check 'upgrade over the existing install succeeds' ($code -eq 0 -and $reg.DisplayVersion -eq $newer) "exit $code, version $($reg.DisplayVersion)"
        Check 'upgrade keeps the install folder' (Test-Path $exe)
        # 4. Downgrade is refused.
        $code = Run-Setup $Setup (Join-Path $work 'downgrade.log')
        $reg = Get-ItemProperty $uninstallKey -ErrorAction SilentlyContinue
        Check 'downgrade is refused' ($code -ne 0 -and $reg.DisplayVersion -eq $newer) "exit $code, version still $($reg.DisplayVersion)"
    } else { Check 'upgrade test (Inno Setup compiler found)' $false 'ISCC.exe not found' }
}
finally {
    # 5. Uninstall (always, so nothing is left behind).
    $unins = Join-Path $installDir 'unins000.exe'
    if (Test-Path $unins) {
        $p = Start-Process $unins -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$(Join-Path $work 'uninstall.log')`"" -Wait -PassThru
        Check 'uninstall exit code 0' ($p.ExitCode -eq 0) "exit $($p.ExitCode)"
        $deadline = (Get-Date).AddSeconds(15)
        while ((Test-Path $unins) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
        Check 'program files removed' (-not (Test-Path (Join-Path $installDir 'AocControlCenter.exe')))
        Check 'registration removed' (-not (Test-Path $uninstallKey))
        Check 'Start Menu shortcut removed' (-not (Test-Path $startMenu))
        $log = Get-Content (Join-Path $work 'uninstall.log') -Raw -ErrorAction SilentlyContinue
        Check 'uninstall never touches user data' ($log -notmatch 'AocControlCenter\\(profiles|snapshots|display-snapshots|profile-snapshots|crash-reports)' ) 'uninstall log has no user-data paths'
    }
    $after = Get-Fingerprint $realData
    Check 'real user data folder is unchanged by install, upgrade and uninstall' ($before -eq $after) $realData
    Check 'desktop shortcut state unchanged' ((Test-Path $desktopLnk) -eq $desktopBefore)
}

$results | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
$outDir = Join-Path $root 'artifacts\validation'
New-Item -ItemType Directory -Force $outDir | Out-Null
$md = @("# Installation validation ($version)", "", "Run on $([Environment]::OSVersion.VersionString), $(Get-Date -Format u).", "", "| Check | Result | Detail |", "|---|---|---|") + ($results | ForEach-Object { "| $($_.Check) | $($_.Result) | $($_.Detail -replace '\|','/') |" })
$md | Set-Content (Join-Path $outDir 'installation-validation.md') -Encoding utf8
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
if ($results | Where-Object Result -eq 'FAIL') { throw 'Installation validation FAILED.' }
Write-Host 'Installation validation passed.' -ForegroundColor Green
