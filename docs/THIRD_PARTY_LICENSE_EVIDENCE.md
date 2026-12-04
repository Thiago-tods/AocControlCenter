# Third-party license evidence

Collected 2026-12-04, read-only, from the local NuGet cache (`%USERPROFILE%\.nuget\packages`) after a normal restore, and from `project.assets.json`. Each entry cites the `.nuspec` shipped inside the package that the build actually resolved. A license is recorded as supported only when the package's own metadata declares it for **that exact version**; nothing is inferred from another version.

The package `.nupkg` files carry NuGet repository signatures (`.signature.p7s`). This audit did not verify those signatures; it read the metadata the restore placed in the cache.

## Packages shipped in the application (resolved versions)

The published folder contains these assemblies at product version `11.0.0` (file version `11.0.26.53018`, build `297acf930fb0…`).

| Package | Version | `license` element in the `.nuspec` | Repository URL in `.nuspec` | License file inside the package | Status |
|---|---|---|---|---|---|
| Microsoft.Extensions.DependencyInjection | 11.0.0 | `expression` = `MIT` | https://github.com/dotnet/dotnet | none (only `THIRD-PARTY-NOTICES.TXT`) | **Supported: MIT** |
| Microsoft.Extensions.DependencyInjection.Abstractions | 11.0.0 | `expression` = `MIT` | same | none | **Supported: MIT** |
| Microsoft.Extensions.Logging | 11.0.0 | `expression` = `MIT` | same | none | **Supported: MIT** |
| Microsoft.Extensions.Logging.Abstractions | 11.0.0 | `expression` = `MIT` | same | none | **Supported: MIT** |
| Microsoft.Extensions.Options | 11.0.0 | `expression` = `MIT` | same | none | **Supported: MIT** |
| Microsoft.Extensions.Primitives | 11.0.0 | `expression` = `MIT` | same | none | **Supported: MIT** |
| System.Diagnostics.DiagnosticSource | 11.0.0 | `expression` = `MIT` | same | none | **Supported: MIT** |

Package SHA-512 values (from the cache, truncated): DependencyInjection `POnQFmvi…`, Logging `Q+nHF6Bi…`, Logging.Abstractions `6Ga5k6Y+…`, Options `VnEjqIY3…`, Primitives `GAPT7e+l…`, DependencyInjection.Abstractions `RXIrtH5F…`, DiagnosticSource `jmPgzzVv…`.

Observations:

- The 11.0.0 packages declare MIT only through the SPDX expression. They contain no separate `LICENSE` file; earlier major versions (8.0.0, 9.0.0) did contain a `LICENSE.TXT`. The earlier statement in `THIRD_PARTY_NOTICES.md` that 11.0.0 was "inferred" is now replaced by this direct evidence.
- Each 11.0.0 package contains a `THIRD-PARTY-NOTICES.TXT` (93,617 bytes for Logging; DependencyInjection's is byte-identical). It is **not** identical to the notices file of the .NET 10.0.15 runtime pack, and it **is shipped** in the installer and ZIP as `licenses/microsoft-extensions/THIRD-PARTY-NOTICES.TXT` (owner decision, 2026-12-04). See the section below.

## Runtime bundled by the self-contained build

| Component | Version | Evidence | Status |
|---|---|---|---|
| Microsoft.NETCore.App.Runtime.win-x64 | 10.0.15 | `.nuspec` license expression `MIT`; pack `LICENSE.TXT` begins "The MIT License (MIT) ... .NET Foundation and Contributors"; `THIRD-PARTY-NOTICES.TXT` present | **Supported: MIT** (both files are shipped in `licenses/dotnet-runtime/`) |
| Microsoft.WindowsDesktop.App.Runtime.win-x64 (WPF) | 10.0.15 | `.nuspec` license expression `MIT`; pack `LICENSE` is the MIT license | **Supported: MIT**. Its own `LICENSE` is not shipped separately (the NETCore pack text is the same MIT text) |

## Installer tool

| Component | Evidence | Status |
|---|---|---|
| Inno Setup 6 (setup stub inside the installer) | See "Inno Setup: evidence and conclusion" below | **Resolved (conclusion from the license text, not legal advice):** the license does not require a separate notice in the product or its documentation; it requires that Inno Setup's own copyright notices stay in place in redistributed binaries, which they do because the stub is not modified. An acknowledgment is optional |

## Build and test only (not shipped)

| Package | Version | Evidence in `.nuspec` | Status |
|---|---|---|---|
| xunit, xunit.core, xunit.assert, xunit.extensibility.core, xunit.extensibility.execution | 2.9.3 | license expression `Apache-2.0` | Supported |
| xunit.analyzers | 1.18.0 | license expression `Apache-2.0` | Supported |
| xunit.runner.visualstudio | 3.1.4 | license expression `Apache-2.0` | Supported |
| **xunit.abstractions** | 2.0.3 | No SPDX expression and no license file in the package; only `licenseUrl` = `https://raw.githubusercontent.com/xunit/xunit/master/license.txt`. See "xunit.abstractions: evidence" below | **Apache-2.0, with a stated caveat:** the license text served at the package's own `licenseUrl` is the Apache License 2.0. The package itself does not declare it, and the URL points to `master`, not to a text pinned to 2.0.3. Test-only; not distributed |
| Microsoft.NET.Test.Sdk, Microsoft.CodeCoverage, Microsoft.TestPlatform.ObjectModel, Microsoft.TestPlatform.TestHost | 17.14.1 | license expression `MIT` | Supported |
| coverlet.collector | 6.0.4 | license expression `MIT` | Supported |
| Newtonsoft.Json (transitive, test host) | 13.0.3 | license expression `MIT`; package contains `LICENSE.md` | Supported |

## xunit.abstractions: evidence

Checked 2026-12-04.

- `.nuspec`: authors and owners "James Newkirk, Brad Wilson"; `projectUrl` https://github.com/xunit/xunit; `licenseUrl` https://raw.githubusercontent.com/xunit/xunit/master/license.txt; no `license` element, no `copyright`.
- Package contents (`.nupkg`): only `xunit.abstractions.dll` and its XML documentation for `net35`, `netstandard1.0` and `netstandard2.0`, plus the signature. No license file.
- Assembly metadata: `LegalCopyright` "Copyright (C) Outercurve Foundation", product "xUnit.net Testing Framework". It names no license.
- The URL named in the package, fetched on 2026-12-04 (HTTP 200, 2,357 bytes, SHA-256 `e9dcf94cc4864ba47aeaaec879cfabaf3feadb813c77af480c3ad14c6de0ed79`): "Copyright (c) .NET Foundation and Contributors ... Licensed under the Apache License, Version 2.0", followed by a separate MIT notice for two code files imported into the xunit repository.
- Same authors, same project, and the other xunit packages in this build (2.9.3, 1.18.0, 3.1.4) declare `Apache-2.0` as an SPDX expression.

Conclusion: Apache-2.0 is supported by the text at the package's declared license URL. Caveats: the package declares no license itself; the copyright holder at the URL (".NET Foundation and Contributors") differs from the one in the 2.0.3 assembly ("Outercurve Foundation"), so the text at `master` is today's text, not a version-pinned one. Because this is a test-only dependency that is not shipped, no obligation arises for the release either way.

## Inno Setup: evidence and conclusion

Checked 2026-12-04 against the installed copy in `%LOCALAPPDATA%\Programs\Inno Setup 6`.

- Version: the installed revision history lists 6.7.3 (2026-05-26) as newest; the built installer's embedded data markers read "Inno Setup Setup Data (6.7.0)" and "Inno Setup Messages (6.5.0)". The compiler banner reads "Copyright (C) 1997-2026 Jordan Russell", "Portions Copyright (C) 2000-2026 Martijn Laan" and "Portions Copyright (C) 2001-2004 Alex Yackimoff".
- `license.txt` (read in full): permission is granted to anyone to use the software for any purpose, including commercial applications, and to alter and redistribute it, provided that (1) source redistributions keep the copyright notices, (2) **binary redistributions retain the copyright notice and web-site addresses that are in place, "for example, in the About boxes"**, (3) the origin is not misrepresented, and "an acknowledgment in the product documentation would be appreciated but is not required", and (4) modified versions are marked as such.
- The setup stub (`Setup.e32`) that becomes part of every installer contains the string "Copyright (C) 1997-2026 Jordan Russell" and the Martijn Laan notice (checked in the stub file). The produced installer holds the stub in compressed form, so that string could not be read in the final `.exe`. Its version resource says "This installation was built with Inno Setup." The project does not modify the stub.

Conclusion: the license text does not require reproducing Inno Setup's notice in the application, in `THIRD_PARTY_NOTICES.md` or in the product documentation. It requires that the notices already in the binary stay in place, which holds because the stub is used unmodified. Listing Inno Setup in `THIRD_PARTY_NOTICES.md` is a courtesy that the license describes as appreciated, not required. This is a reading of the license text, not legal advice.

## Microsoft.Extensions 11.0.0: package notices versus the runtime notices

Checked 2026-12-04.

- All seven 11.0.0 packages in the build carry a byte-identical `THIRD-PARTY-NOTICES.TXT` (93,617 bytes). It is the notice file of the whole .NET repository (`dotnet/dotnet`), not a list specific to the Extensions assemblies.
- The runtime pack 10.0.15 notices (shipped in `licenses/dotnet-runtime/`, 78,041 bytes) list 46 components; the package notices list 48. Compared by their "License notice for ..." headings, **three components appear only in the package file**: `zstd`, `ANTLR 4` and `Intel Decimal Floating-Point Math Library`; one component appears only in the runtime file.
- Nothing in the packages or the notice files says that the Microsoft.Extensions assemblies contain code from those three components. They relate to other parts of the .NET repository, but this audit could not verify that from authoritative metadata.

Conclusion: no change to the release was *required by the evidence found*. The Microsoft.Extensions assemblies are Microsoft code under MIT, and the runtime notices already shipped cover almost the whole repository-wide list. As a low-cost precaution (about 93 KB) that closes the three-component gap, **the owner decided on 2026-12-04 to ship the package-level file**. `scripts/Build-Release.ps1` now copies it to `licenses/microsoft-extensions/THIRD-PARTY-NOTICES.TXT` in the publish folder (so into both the installer and the portable ZIP) and refuses to build unless all seven packages carry the byte-identical file.

## Open items

1. **Version-pinned xunit.abstractions license text:** not verified (test-only; no release impact).
2. This is an engineering evidence check, not legal advice.
