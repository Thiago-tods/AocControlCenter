# GitHub preparation (nothing has been published)

The project is **not a Git repository**, and nothing has been initialized, committed, pushed, uploaded or published. Do those only after the owner approves each step. The license is **MIT** with the copyright holder confirmed by the owner ([LICENSE_DECISION.md](LICENSE_DECISION.md)). Public visibility is intended, but nothing is published until the owner authorizes each step. Related documents: [GITHUB_SETTINGS_RECOMMENDATIONS.md](GITHUB_SETTINGS_RECOMMENDATIONS.md), [THIRD_PARTY_LICENSE_EVIDENCE.md](THIRD_PARTY_LICENSE_EVIDENCE.md).

## Repository contents

`README.md`, `LICENSE`, `THIRD_PARTY_NOTICES.md`, `SECURITY.md`, `CONTRIBUTING.md`, `CODE_OF_CONDUCT.md`, `CHANGELOG.md`, `.gitignore`, `.editorconfig`, `.github/`, `Directory.Build.props`, `AocControlCenter.slnx`, `src/`, `tests/`, `installer/`, `scripts/` and `docs/`. In `docs/`, the hardware diagnostics and two screenshots are published only as their sanitized copies. The `artifacts/` folder is ignored; release files are uploaded as release assets, never committed. The internal pre-publication audit documents are private and are not part of the repository contents.

## Suggested release

- **Tag:** `v1.0.0` (annotated). **Title:** `AOC Control Center 1.0.0`.
- **Pre-release flag:** not needed, but the description must carry the hardware warning below.

## Release assets

| Asset | Source |
|---|---|
| `AOCControlCenter-1.0.0-win-x64-setup.exe` | `artifacts/release` |
| `AOCControlCenter-1.0.0-win-x64-portable.zip` | `artifacts/release` |
| `SHA256SUMS.txt` | `artifacts/release` |
| `release-manifest.json` | `artifacts/release` |
| `RELEASE_NOTES.md` | `release-notes/v1.0.0.md` |

## Release description (draft)

> **AOC Control Center 1.0.0** controls an AOC 22B30HM23 monitor from Windows: picture, color, input, Windows display modes, profiles and automation. English and Brazilian Portuguese.
>
> **Hardware status (read before using):** brightness, contrast and red gain are verified on a real AOC 22B30HM23. Green/blue gain, input switching and Windows display changes (including profile display changes, off by default) are implemented and tested against fakes but **not physically verified**. A color preset write was rejected by the monitor (I2C error 0xC0262582) and is not retried. Only one monitor model has been tested.
>
> **Install:** run the setup (no administrator rights needed) or unzip the portable build. Windows 10/11 x64; the .NET runtime is included.
>
> **Not code-signed.** SmartScreen may warn about an unknown publisher. Verify the SHA-256 in `SHA256SUMS.txt` before running.
>
> **Privacy:** no network access, no telemetry; crash reports stay on your computer.
>
> Full notes: RELEASE_NOTES.md. Not affiliated with or endorsed by AOC.

## Suggested labels and topics

Topics: `csharp`, `dotnet`, `wpf`, `windows`, `monitor-control`, `ddc-ci`, `display-management`, `desktop-application`. Labels: `hardware-verification`, `localization`, `installer`.
