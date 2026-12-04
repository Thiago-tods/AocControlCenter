# Security review (v1.0.0)

Scope: the application, its installer and its release process. Reviewed by reading the code and running the checks listed under each heading. This is an engineering review, not a third-party audit.

## Summary

| Area | Result |
|---|---|
| NuGet dependencies | No known vulnerabilities (direct and transitive); only `Microsoft.Extensions.*` in production |
| Native interop | 22 P/Invoke declarations into Windows system DLLs; **one finding fixed** (DLL search path) |
| Network | None. No HTTP, socket, update or telemetry code exists; a test fails the build if any appears |
| Starting programs | None. No code starts a process; a test enforces it |
| Imported profile files | Validated and bounded; **hardening added in this release** |
| File permissions | Per-user data folder, atomic writes, snapshots never overwritten |
| Installer | Per-user, no elevation by default, no startup entry, never deletes user data |
| Logs and crash reports | Local only, user and machine names removed, nothing uploaded |
| Code signing | **Not signed** in v1.0.0 (no certificate exists); documented below |

## Dependency audit

Command: `dotnet list AocControlCenter.slnx package --vulnerable --include-transitive` (NuGet audit mode `all`, level `low`, enabled for every build in `Directory.Build.props`).

- Production packages: `Microsoft.Extensions.DependencyInjection` 11.0.0, `Microsoft.Extensions.Logging` 11.0.0, `Microsoft.Extensions.Logging.Abstractions` 11.0.0 and their transitive packages (`Microsoft.Extensions.Options`, `Primitives`, `DependencyInjection.Abstractions`, `System.Diagnostics.DiagnosticSource`). **Result: no vulnerable packages in any project, including the test projects.**
- `dotnet list package --deprecated`: only `xunit` 2.9.3 in the test projects is flagged (legacy; successor xunit.v3). It is not shipped. Migrating the tests is optional future work.
- The runtime packs bundled by the self-contained publish (`Microsoft.NETCore.App.Runtime.win-x64`, `Microsoft.WindowsDesktop.App.Runtime.win-x64`) are Microsoft's; a self-contained app does **not** receive runtime security fixes automatically, so a new release is needed when .NET issues a security servicing update. See the release process.
- A test (`Runtime_dependencies_stay_minimal`) fails if a non-`Microsoft.Extensions` package is added to production code without a deliberate change.

## Native interop

All P/Invokes are in `Hardware/Native`, `Windows/Display`, `Windows` providers and `App/Services/PlatformServices.cs` (`dxva2`, `user32`, `shcore`, `dwmapi`).

- Every declaration names a system DLL without a path, uses `ExactSpelling` or an explicit Unicode entry point, and sets `SetLastError` where the error is read.
- **Finding (fixed): DLL search path.** By default .NET looks for the library in the application folder first. A per-user install is a folder the user can write to, so a planted `dxva2.dll` next to the program could have been loaded. All three assemblies with P/Invokes now declare `[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]`. Tests check the attribute and that no declaration contains a path.
- Write paths: there is one monitor write import (`NativeWriteMethods`, behind `IMonitorWriteNativeApi`) and one display write import (`NativeDisplayWriteMethods`, `ChangeDisplaySettingsEx`). Reflection tests ensure no other type imports a write function and that only the writer services hold the write interfaces.
- Physical monitor handles are owned by `PhysicalMonitorSet`, which calls `DestroyPhysicalMonitors` exactly once (finalizer included).
- No `unsafe` code, no `AllowUnsafeBlocks`.

## Imported profile files

Profile files are untrusted input. They pass through `ProfileJson.Deserialize` and `ProfileValidator` before anything is accepted:

- size limit (1,000,000 characters), JSON depth limit 16, at most 200 profiles per file;
- a version newer than the app understands is refused; a malformed or wrongly typed field is refused with a reason, never half-imported;
- name 1 to 60 characters, no control characters; description at most 500 characters, no control characters; program name is a bare file name (no path separators, no drive, no control characters, at most 128 characters);
- resolution at most 16384, refresh rate 1 to 1000 Hz, percentages 0 to 100;
- an import is all-or-nothing; every imported profile gets a **new id** (a file cannot overwrite or impersonate a built-in) and a unique name;
- unknown members are ignored: the model has no field that can hold a command, argument or script, so nothing in a profile can start a program. The "program" field is only compared with running process names for automation rules the user enabled.
- Profiles can never set the input source or a color preset, whatever the file says.

Tests: `ProfileImportSecurityTests` (malformed, oversized, deep, crowded, dangerous values, version 0 migration, frozen v1 format).

Other JSON files (settings, selected monitor, snapshots, history, automation) live in the user's own data folder and are written by the app; a damaged one is set aside with a timestamp (never deleted or overwritten) and the app continues with defaults.

## File permissions and data

Data lives in `%LOCALAPPDATA%\AocControlCenter`, which inherits the per-user ACL of the Windows profile. Writes go to a temporary file and are renamed over the target, so a crash never leaves a half-written file. Recovery snapshots are written once and never overwritten. Nothing is written to Program Files, the registry (except the opt-in *Start with Windows* value) or any shared location. The `AOC_CONTROL_CENTER_DATA` environment variable redirects the data folder (used by the tests); it is not a security boundary.

## Executable detection rules

Automation can start a profile when a named program runs. Detection compares process **names** only (`Process.GetProcesses()`): no module inspection, no window inspection, no hooks, no handles opened to other processes. A program that uses a watched name can only cause the profile the user chose to be applied (no privilege or data is gained, and display changes from profiles are off by default).

## Installer permissions

Per-user install by default (`PrivilegesRequired=lowest`): no UAC prompt and no writes to protected locations. Choosing an all-users install in the dialog elevates, and then the files sit under Program Files with its normal ACL. A per-user install folder is writable by the same user, which is inherent to per-user installs; it does not grant any privilege. The executable manifest requests `asInvoker`; nothing in the product runs elevated. The installer adds no startup entry and no services, and its uninstaller removes only the program folder and shortcuts. Downgrades are refused. Checks: `ReleaseConfigTests` and `scripts\Test-Installer.ps1`.

## Sensitive information in logs

The app log is in memory only (shown on the Diagnostics page) and holds operation names, Windows error codes and monitor identifiers. Crash reports are local text files; the Windows user name, the user-profile path and the computer name are replaced before writing. They contain no profile contents, settings or serial numbers beyond what appears in an error message, and are never transmitted. Unobserved background exceptions, UI exceptions and fatal exceptions all go through the same handler.

## Updates

There is no automatic updater and no network code. Updating is manual: download the new installer, check its SHA-256 against the release, run it. An updater that downloads and runs binaries needs a verified trust chain (signed releases, a pinned publisher, signature verification before execution, rollback) that does not exist yet, so it was deliberately not built.

## Code signing

v1.0.0 is **not code-signed**; `release-manifest.json` says `"codeSigned": false`. No certificate, publisher name or identity has been invented. To sign a future release, the owner must first decide the legal publisher name and obtain a code-signing certificate (an OV/EV Authenticode certificate from a public CA, or a managed signing service). Then:

1. Sign `AocControlCenter.exe` and the app's own DLLs (the .NET runtime files are already signed by Microsoft) with SHA-256 and an RFC 3161 timestamp, for example `signtool sign /fd SHA256 /tr <timestamp-url> /td SHA256 /a <file>`.
2. Sign the installer and its uninstaller: define a `SignTool` in the Inno Setup configuration and add `SignTool=<name>` and `SignedUninstaller=yes` to `[Setup]`.
3. Set the same publisher name in `Directory.Build.props` (`Company`), the installer (`AppPublisher`) and the release manifest, and flip `codeSigned` to true.
4. Keep the private key out of the repository and out of build logs.

Until then SmartScreen will warn, and users should verify the SHA-256 checksum.

## Reporting a vulnerability

The owner's chosen method is GitHub private vulnerability reporting, described in the root [`SECURITY.md`](../SECURITY.md). It is **not enabled yet**: the repository has not been created, and the owner must turn the setting on manually after creation. Until then there is no active reporting channel. No e-mail address or other security contact exists. Report privately, and allow reasonable time for a fix before any public disclosure.
