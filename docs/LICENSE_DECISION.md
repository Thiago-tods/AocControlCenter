# License decision: MIT

The owner chose the **MIT License** for AOC Control Center and for public distribution. The root [LICENSE](../LICENSE) contains the complete standard MIT text.

## Status

| Item | State |
|---|---|
| License | **MIT** |
| Copyright holder | **Thiago Oliveira da Silva**, confirmed by the owner: `Copyright (c) 2026 Thiago Oliveira da Silva` |
| Build and installer metadata | `Directory.Build.props` (`Company`, `Authors`, `Copyright`) and `installer/AocControlCenter.iss` (`AppPublisher`, `AppCopyright`, `VersionInfoCompany`, `VersionInfoCopyright`) use the same name |
| Third-party components | Keep their own licenses; MIT here does not override them. See [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md) and [sbom.cdx.json](sbom.cdx.json). |
| Packages | The installer and the portable ZIP both contain `LICENSE`, `THIRD_PARTY_NOTICES.md`, the .NET runtime's `LICENSE.TXT` and `THIRD-PARTY-NOTICES.TXT` (`licenses/dotnet-runtime/`) and the Microsoft.Extensions package `THIRD-PARTY-NOTICES.TXT` (`licenses/microsoft-extensions/`). `scripts/Build-Release.ps1` refuses to build if `LICENSE` is missing or still has a placeholder. The installer shows the license on a page before installing. |
| Code signing | None. No certificate or signing identity exists. |
| Security reporting | **Owner's choice: GitHub private vulnerability reporting.** Pending: it must be enabled in the repository settings after the repository is created. No e-mail address or other contact exists or was invented. `CODE_OF_CONDUCT.md` still needs a conduct contact. |

## Trademarks

"AOC" and the monitor model names belong to their owner. The project is not affiliated with, endorsed by or sponsored by AOC, and says so in the README, the app and the installer.

## Notes

- `PackageLicenseExpression` is only needed if packages are ever published to NuGet.
- The installer `.exe` contains Inno Setup's setup stub, which its license allows; it is listed in the third-party notices.
