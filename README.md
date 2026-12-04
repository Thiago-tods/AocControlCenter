# AOC Control Center

<img src="docs/images/app-icon.png" alt="AOC Control Center icon" width="96" align="right">

A Windows desktop app that controls an **AOC 22B30HM23** monitor (hardware ID AOC2203) from one place: picture settings, color, input source, Windows display modes, saved profiles and automation. English and Brazilian Portuguese, dark and light themes.

> **Version 1.0.0.** Only three monitor features have been verified on the physical monitor: **brightness, contrast and red gain**. Everything else is implemented and tested against fakes but is **not physically verified** (see [Hardware compatibility](#hardware-compatibility)). This project is not affiliated with or endorsed by AOC.

## Screenshots

**These screenshots are simulated, not photos or captures of real hardware.** They are rendered by the automated UI tests from a fake monitor, so every value (for example the 2560 × 1440 resolution in the sidebar) is test data, not a reading from the real monitor. What was actually verified on hardware is listed under [Hardware compatibility](#hardware-compatibility).

| | |
|---|---|
| ![Dashboard](docs/images/en-dark-Dashboard.png) | ![Picture](docs/images/en-dark-Picture.png) |
| ![Color](docs/images/en-dark-Color.png) | ![Display](docs/images/en-dark-Display.png) |
| ![Profiles](docs/images/en-dark-Profiles.png) | ![Profiles in Portuguese](docs/images/pt-BR-dark-Profiles.png) |
| ![Diagnostics](docs/images/en-dark-Diagnostics.png) | ![Light theme](docs/images/en-light-Dashboard.png) |

## Features

- **Dashboard**: connection state, monitor identity and a summary of what can be controlled.
- **Picture**: brightness and contrast, with read-back verification of every write and a snapshot taken before the first change.
- **Color**: red, green and blue gain and the color preset list reported by the monitor.
- **Input**: input source selection, always behind a confirmation dialog.
- **Display**: Windows resolution, refresh rate and orientation of one display at a time, through a transactional workflow with a Keep/Revert countdown and automatic restore. Scaling is read-only.
- **Profiles and automation**: Gaming, Work, Night and Custom profiles (editable, importable and exportable), history, *Restore previous settings*, and optional rules (time of day, application running, startup, unlock, exit). Example rules ship disabled.
- **Diagnostics**: capabilities, VCP codes, recent operations and errors.
- **Settings**: language (system, English, Português), theme (dark, light, system), *Start with Windows* (off by default).
- **Safety**: monitor selection by stable identity, no writes at startup, snapshots before every change, one instance at a time, local-only crash reports, no network access of any kind.

## Supported systems

| | |
|---|---|
| Operating system | Windows 10 (64-bit) and Windows 11 |
| Architecture | x64 |
| Runtime | Included (self-contained .NET 10); nothing to install |
| Monitor | AOC 22B30HM23 (AOC2203). Other monitors are untested. |
| Needs | A monitor connection that carries DDC/CI (DVI, HDMI, DisplayPort, VGA) and DDC/CI enabled in the monitor's own menu |

## Hardware compatibility

| Status | Features |
|---|---|
| **Physically verified** on an AOC 22B30HM23 | Brightness, contrast, red gain |
| **Implemented, not physically verified** | Green gain and blue gain (unit-tested only), input switching, Windows display changes (resolution, refresh rate, orientation), profile display changes (off by default) |
| **Known limitation** | A color preset write was rejected by the monitor with I2C error `0xC0262582`; it was not retried and preset changes should be treated as unreliable on this model |

Details, test dates and what was checked: [docs/HARDWARE_COMPATIBILITY.md](docs/HARDWARE_COMPATIBILITY.md).

## Installation

Download `AOCControlCenter-1.0.0-win-x64-setup.exe` (installer) or `AOCControlCenter-1.0.0-win-x64-portable.zip` from the release, check its SHA-256 against `SHA256SUMS.txt`, and run it. No administrator rights are needed. The build is **not code-signed**, so Windows SmartScreen may warn about an unknown publisher. Full instructions: [docs/INSTALLATION.md](docs/INSTALLATION.md).

## Documentation

| Document | Contents |
|---|---|
| [User guide](docs/USER_GUIDE.md) | Every page and workflow |
| [Installation](docs/INSTALLATION.md) | Installer, portable build, upgrades, uninstalling, your data |
| [Troubleshooting](docs/TROUBLESHOOTING.md) | Monitor not found, writes failing, display recovery, crash reports |
| [Hardware compatibility](docs/HARDWARE_COMPATIBILITY.md) | What was and was not tested on the monitor, and what is redacted in the published diagnostic files |
| [Hardware diagnostics](docs/hardware-diagnostics/README.md) | Read-only reports, how to regenerate them, sprint-by-sprint hardware notes |
| [Security review](docs/SECURITY.md) | Dependencies, interop, imports, installer, signing |
| [Release process](docs/RELEASE_PROCESS.md) | How a release is built, validated and versioned |
| [Changelog](CHANGELOG.md) | Release history |
| [Licensing](docs/LICENSE_DECISION.md) | MIT, copyright Thiago Oliveira da Silva |
| [Third-party notices](THIRD_PARTY_NOTICES.md) | Dependency licenses; [SBOM](docs/sbom.cdx.json) |

## Architecture

```
src/
  AocControlCenter.Core            Models, validation, parsing, profile/automation rules, versions. No I/O, no Windows APIs.
  AocControlCenter.Hardware        DDC/CI over dxva2: discovery, capabilities, the single gated write path.
  AocControlCenter.Windows         Display enumeration and the single ChangeDisplaySettingsEx write path, recovery service.
  AocControlCenter.Infrastructure  JSON stores (atomic writes, unreadable files set aside, never overwritten).
  AocControlCenter.App             WPF shell: MVVM view models, views, localization, theme, services, automation engine.
tests/                             Core, Hardware and App tests. Everything runs against fakes.
installer/                         Inno Setup script and branding.
scripts/                           Repeatable release scripts.
```

Key rules: every write goes through one audited path per subsystem (enforced by reflection tests); a snapshot is saved before any change; success is reported only after a read-back; profiles never change the input source or color preset; nothing is written at startup.

## Technology

C# / .NET 10, WPF with hand-written MVVM, Microsoft.Extensions.DependencyInjection and Logging, `System.Text.Json`, xUnit, Inno Setup 6 for the installer. The only NuGet packages are `Microsoft.Extensions.*`.

## Build

Requirements: Windows 10/11, the .NET 10 SDK. Inno Setup 6 is needed only to build the installer.

```powershell
dotnet restore
dotnet build --no-restore
dotnet build -c Release --no-restore
dotnet publish src/AocControlCenter.App/AocControlCenter.App.csproj -c Release -r win-x64 --self-contained true
```

Everything for a release (clean build, tests, publish, self-check, portable zip, installer, manifest, checksums):

```powershell
scripts\Build-Release.ps1
scripts\Test-Installer.ps1      # isolated install / upgrade / downgrade / uninstall check
```

## Testing

```powershell
dotnet test
```

The suite never touches a monitor or the display configuration. Tests that could (physical writes, real display changes) are opt-in through environment variables and are **not** part of `dotnet test` or the release build; the physical display tests have not been run (see [HARDWARE_COMPATIBILITY.md](docs/HARDWARE_COMPATIBILITY.md)). To save screenshots of every page, set `AOC_UI_SNAPSHOT_DIR` before running the App tests. To keep a TRX log for diagnosing failures, see [docs/TESTING.md](docs/TESTING.md).

## Known limitations

- Only brightness, contrast and red gain are physically verified; see above.
- Display changes from profiles are off by default and unverified on hardware.
- One monitor model has been tested. Other models, and two identical monitors at once, are not supported.
- The monitor's own "save settings" command is not sent.
- Automation runs only while the app is running.
- Not code-signed; updates are manual (download a new installer, run it over the old install).
- Single-file and trimmed builds are not offered (WPF and reflection-based features are not trim-safe).

## License

Released under the [MIT License](LICENSE). Third-party components keep their own licenses; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). Background: [docs/LICENSE_DECISION.md](docs/LICENSE_DECISION.md).

## Contributing and security

See [CONTRIBUTING.md](CONTRIBUTING.md), [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) and [SECURITY.md](SECURITY.md) (report vulnerabilities privately).

## Trademark disclaimer

AOC and the model names mentioned here are trademarks of their respective owners. AOC Control Center is an independent project; it is **not affiliated with, endorsed by or sponsored by AOC** or its parent companies. Names are used only to say which monitor the software was tested with.
