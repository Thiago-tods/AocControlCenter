; AOC Control Center installer (Inno Setup).
; Build with scripts\Build-Installer.ps1, which passes the version and the publish folder. Defaults below match v1.0.0.
;
; Design decisions (see docs\RELEASE_PROCESS.md):
;  - Per-user install by default: no administrator rights, no UAC prompt. The user may choose an all-users install in the dialog.
;  - Nothing is added to Windows startup. The app has its own, off-by-default "Start with Windows" setting.
;  - User data (%LOCALAPPDATA%\AocControlCenter: profiles, settings, recovery snapshots, crash reports) is never touched by
;    install, upgrade or uninstall. There is deliberately no [UninstallDelete] entry for it.
;  - Downgrades are refused; upgrades and repairs install over the same AppId in place.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef AppVersionNumeric
  #define AppVersionNumeric "1.0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\installer"
#endif

#define AppName "AOC Control Center"
#define AppExe "AocControlCenter.exe"
#define AppGuid "B7D6C0A4-5E3F-4C57-9B0E-6A1F0C100001"
#define AppMutexName "AocControlCenter.SingleInstance"

[Setup]
AppId={{{#AppGuid}}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Thiago Oliveira da Silva
AppCopyright=Copyright (c) 2026 Thiago Oliveira da Silva
VersionInfoVersion={#AppVersionNumeric}
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}
VersionInfoCompany=Thiago Oliveira da Silva
VersionInfoCopyright=Copyright (c) 2026 Thiago Oliveira da Silva
LicenseFile={#SourceDir}\LICENSE
VersionInfoDescription={#AppName} setup
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
UsePreviousAppDir=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
AppMutex={#AppMutexName}
CloseApplications=yes
RestartApplications=no
OutputDir={#OutputDir}
OutputBaseFilename=AOCControlCenter-{#AppVersion}-win-x64-setup
SetupIconFile=..\src\AocControlCenter.App\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
WizardImageFile=wizard-large.bmp
WizardSmallImageFile=wizard-small.bmp
InfoBeforeFile=InstallNotice.txt
Compression=lzma2/max
SolidCompression=yes
SetupLogging=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#AppGuid}}_is1';

// Reads "major.minor.patch" (ignoring any -prerelease or +build suffix) into a comparable number; Pre is 1 for a pre-release.
procedure ParseVersion(const Text: String; var Value: Int64; var Pre: Integer);
var
  S, Part: String;
  I, P, Index: Integer;
  Parts: array[0..2] of Int64;
begin
  S := Text;
  Pre := 0;
  P := Pos('+', S);
  if P > 0 then S := Copy(S, 1, P - 1);
  P := Pos('-', S);
  if P > 0 then begin Pre := 1; S := Copy(S, 1, P - 1); end;
  for I := 0 to 2 do Parts[I] := 0;
  Index := 0;
  while (S <> '') and (Index < 3) do
  begin
    P := Pos('.', S);
    if P = 0 then begin Part := S; S := ''; end
    else begin Part := Copy(S, 1, P - 1); S := Copy(S, P + 1, Length(S)); end;
    Parts[Index] := StrToInt64Def(Part, 0);
    Index := Index + 1;
  end;
  Value := Parts[0] * 1000000000000 + Parts[1] * 1000000 + Parts[2];
end;

// Negative: A is older than B; zero: same; positive: newer.
function CompareVersions(const A, B: String): Integer;
var
  VA, VB: Int64;
  PA, PB: Integer;
begin
  ParseVersion(A, VA, PA);
  ParseVersion(B, VB, PB);
  if VA < VB then Result := -1
  else if VA > VB then Result := 1
  else Result := PB - PA;   // a final release is newer than its pre-releases
end;

function InstalledVersion(var Version: String): Boolean;
begin
  Result := RegQueryStringValue(HKCU, UninstallKey, 'DisplayVersion', Version)
         or RegQueryStringValue(HKLM, UninstallKey, 'DisplayVersion', Version);
end;

function InitializeSetup(): Boolean;
var
  Existing: String;
begin
  Result := True;
  if InstalledVersion(Existing) and (CompareVersions('{#AppVersion}', Existing) < 0) then
  begin
    MsgBox('A newer version of {#AppName} (' + Existing + ') is already installed, so this older installer (' + '{#AppVersion}' +
           ') will not replace it.' + #13#10#13#10 + 'Uninstall the newer version first if you really want to go back. Your profiles and recovery snapshots are kept either way.',
           mbError, MB_OK);
    Result := False;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usPostUninstall) and (not UninstallSilent) then
    MsgBox('{#AppName} was removed.' + #13#10#13#10 + 'Your profiles, settings and recovery snapshots were kept in:' + #13#10 +
           ExpandConstant('{localappdata}\AocControlCenter') + #13#10#13#10 + 'Delete that folder yourself only if you no longer need them.',
           mbInformation, MB_OK);
end;
