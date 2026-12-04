# Release process

How AOC Control Center is built, validated, packaged and versioned. Nothing here commits, pushes, signs, uploads or publishes: those steps need the owner's separate approval.

## Release architecture

```
Directory.Build.props      Single source of the version (1.0.0) and product metadata
src/AocControlCenter.App   Self-contained win-x64 publish  ->  artifacts/publish
installer/                 Inno Setup script + branding     ->  artifacts/installer/*-setup.exe
scripts/Build-Release.ps1  Restore, build, test, publish, self-check, zip, installer, manifest, checksums -> artifacts/release
scripts/Test-Installer.ps1 Isolated install / upgrade / downgrade / uninstall validation -> artifacts/validation
docs/hardware-status.json  The verified / not verified statement copied into every manifest
```

The installer and the portable zip are made from the **same publish folder**, so they always carry the same version. The version in `Directory.Build.props` flows into every assembly (`AssemblyVersion`, `FileVersion`, `InformationalVersion`), the executable's file properties, the About section, the installer (`AppVersion`), the file names and the manifest. Tests fail if any of them disagree.

## Publishing configuration

```powershell
dotnet publish src/AocControlCenter.App/AocControlCenter.App.csproj -c Release -r win-x64 --self-contained true
```

| Setting | Value | Why |
|---|---|---|
| Runtime identifier | `win-x64` | The only supported platform |
| Deployment | Self-contained, .NET 10 runtime included | Nothing to install; no runtime mismatch |
| Configuration | Release, debug symbols off | Smaller, production metadata |
| Trimming | **Off** | WPF is not trim-safe; DI, resource lookup (`ResourceManager`), XAML and JSON serialization are reflection-based. Trimming risks runtime failures that tests cannot all see. |
| Single file | **Off** (evaluated) | Measured: a single-file build is the same size (126.6 MB vs 133.2 MB as a folder) because WPF's native libraries still have to be extracted, and its first start took about 2.1 s against 1.0 s for the folder build in the package self-check. Without the ability to run and look at every window of a single-file build as part of the release, the risk is not justified; the folder build is fully exercised by the tests and the self-check. Revisit if size or distribution becomes a problem and a UI smoke test exists. |
| ReadyToRun | Off | Not needed; avoids another untested variable |
| Satellite languages | `en;pt-BR` | Drops the framework's unused translations |
| Output | About 133 MB on disk, 274 files; the installer and zip are compressed to a fraction | |

### Package self-check

`AocControlCenter.exe --self-check <report.json>` loads the assemblies, resolves the native libraries from System32, builds the full service graph, reads both languages and the theme resources, then exits. It opens no window, reads no monitor, changes no display, starts no automation and writes only the report. The release script and the installer validation both run it on the real published output, which is how "production dependency loading" is verified.

## Installer decision: Inno Setup 6 (over WiX)

| | Inno Setup | WiX (MSI) |
|---|---|---|
| Per-user install without elevation | Built in (`PrivilegesRequired=lowest`, optional all-users in the dialog) | Possible but needs per-user authoring and is awkward |
| Script size and repeatability | One readable script, one `ISCC` command | Several files, more tooling to learn and maintain |
| Version-aware upgrade, downgrade refusal | A few lines of `[Code]`; same `AppId` upgrades in place | Built in (major upgrade) |
| Close a running copy | `AppMutex` + `CloseApplications` | Restart Manager / custom actions |
| Branding and languages | Wizard images, English and Brazilian Portuguese supplied | Possible with more work |
| Enterprise deployment (GPO/SCCM, MSI transforms) | Silent switches only | **Better** |
| Already available on the build machine | Yes (Inno Setup 6, per-user install) | No |

**Choice: Inno Setup.** The product is a single-user desktop tool, not an enterprise-managed application, so the per-user, no-elevation, easy-to-audit installer matters more than MSI features. If enterprise deployment is ever needed, add a WiX package later; the publish folder is installer-neutral.

Installer behaviour (all pinned by `ReleaseConfigTests` and verified by `scripts\Test-Installer.ps1`): Windows 10+ x64 only; installation folder selectable (default per-user Programs); Start Menu shortcut; desktop shortcut optional and off by default; **no Windows startup entry**; running app is detected by the single-instance mutex; downgrades are refused with a clear message; version-aware upgrade over the same `AppId`; `/LOG` support; uninstall removes program files and shortcuts and **never touches** `%LOCALAPPDATA%\AocControlCenter` (profiles, settings, snapshots, crash reports), telling the user so.

## Building a release

```powershell
scripts\Build-Release.ps1          # everything, ~3 minutes
scripts\Test-Installer.ps1         # isolated install validation
```

`Build-Release.ps1` runs, in order: `dotnet restore`, `dotnet build --no-restore` (Debug), `dotnet build -c Release --no-restore --no-incremental` (clean), `dotnet test -c Release`, the `dotnet publish` command above, the package self-check, the portable zip, the Inno Setup compile, then writes the checksums and manifest. It never runs physical hardware tests (they stay opt-in) and never uses Git or the network (apart from NuGet restore).

Artifacts in `artifacts\release`:

| File | Purpose |
|---|---|
| `AOCControlCenter-<v>-win-x64-setup.exe` | Installer |
| `AOCControlCenter-<v>-win-x64-portable.zip` | Portable build (same files, plus `PORTABLE.txt`) |
| `SHA256SUMS.txt` | `sha256  filename` lines |
| `release-manifest.json` | Version, build time, runtime, artifacts with size and hash, data schema versions, hardware statement, `codeSigned` |
| `RELEASE_NOTES.md`, `CHANGELOG.md` | Notes |
| `docs\` | User guide, installation, troubleshooting, hardware compatibility, release process, security |

## Release checklist

1. Update the version in `Directory.Build.props`, the two defaults in `installer\AocControlCenter.iss`, `CHANGELOG.md` and `release-notes\v<version>.md`. (`ReleaseConfigTests` fails if they disagree.)
2. Re-read `docs\hardware-status.json` and `docs\HARDWARE_COMPATIBILITY.md`: they may only claim what has been physically verified. Never promote a feature to "verified" without a recorded test.
3. Run `dotnet list AocControlCenter.slnx package --vulnerable --include-transitive`; update packages and the .NET SDK/runtime if a security fix exists (self-contained apps do not get runtime fixes automatically).
4. `scripts\Build-Release.ps1`, then `scripts\Test-Installer.ps1`.
5. Verify the checksums, open the notes, and get the owner's approval before any distribution.
6. (When a signing certificate exists) sign before computing checksums; see [SECURITY.md](SECURITY.md#code-signing).
7. Tag and publish only with the owner's explicit approval; see [GITHUB_RELEASE.md](GITHUB_RELEASE.md).

## Update strategy

- **Versioning:** [Semantic Versioning 2.0.0](https://semver.org): MAJOR for incompatible changes (including data older versions cannot read), MINOR for compatible features, PATCH for fixes; pre-releases such as `1.1.0-rc.1` sort before the final release. `AocControlCenter.Core.Releases.SemanticVersion` implements parsing and comparison and `UpgradePolicy` classifies fresh install, upgrade, reinstall and downgrade; the installer script applies the same rule.
- **Manual updates for v1.0.0:** download the new installer, verify the checksum, run it over the existing install. No automatic updater exists (it would need signed releases and verified downloads; see [SECURITY.md](SECURITY.md#updates)).
- **Release manifest:** `release-manifest.json` (`ReleaseManifest` in Core validates it: semantic version, plain file names, lower-case SHA-256, sizes, known kinds). It is for people and scripts; the app never reads or downloads it.
- **User data migration policy:** within a major version, data files only gain optional fields and older files are migrated when read (profiles have `schemaVersion`, with a version 0 migration already in place). A file written by a **newer** schema is refused and set aside, never overwritten or guessed. A new **major** version may change formats; its release notes must say so, and the previous files are kept untouched before migration. Recovery snapshots are never rewritten or deleted by an upgrade. A frozen v1 fixture test guards the format for all 1.x releases. Uninstall never deletes data.
- **Upgrade compatibility:** the installer upgrades in place over the same `AppId`, preserves the chosen folder, and refuses downgrades. A downgrade by hand (uninstall, install older) is possible because data of newer schemas is set aside rather than damaged.
- **Release notes format** (`release-notes\v<version>.md`): *Summary*, *Hardware status* (verified / not verified / limitations, copied from `hardware-status.json`), *What's new*, *Fixes*, *Security*, *Known limitations*, *Upgrade notes* (data migration, anything manual), *Files and SHA-256*.
- **Security updates:** because the runtime is bundled, publish a patch release when a .NET security update ships.
