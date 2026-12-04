# Contributing

Thanks for your interest. This project controls real monitor hardware, so changes are held to a safety bar. Please read this page before opening a pull request.

## Ground rules

1. **No tests may write to a real monitor or change the real display configuration.** Everything in `dotnet test` runs against fakes. Opt-in hardware tests are controlled by environment variables and must stay out of CI.
2. **Do not claim a feature works on hardware unless it was verified on hardware.** Hardware status lives in `docs/hardware-status.json`; tests check that the README, manifest and docs agree with it.
3. **Keep writes on the audited paths.** Monitor writes go through the single gated write path in `AocControlCenter.Hardware`; display writes through the one in `AocControlCenter.Windows`. Reflection tests enforce this.
4. **No network access and no starting of other programs** in `src`. A test scans for both.
5. **No new runtime NuGet packages** without discussion (only `Microsoft.Extensions.*` today; a test enforces it).
6. **Privacy:** never commit monitor serial numbers, device instance paths, your user name, machine name or local paths. Redact logs and reports before attaching them. This includes the PnP device instance ID, the driver-slot number at the end of a monitor device ID, and the exact time of diagnostic runs.

## Getting set up

Requirements: Windows 10/11 and the .NET 10 SDK.

```powershell
dotnet restore
dotnet build --no-restore
dotnet test --no-build
```

The build must finish with no warnings and the tests must pass.

## Pull requests

- One logical change per pull request, with tests for new behavior.
- Match the existing style (`.editorconfig`). Prefer small, readable code over clever code.
- UI text must exist in both English and Brazilian Portuguese (a test checks that every key has both).
- Update `CHANGELOG.md` for user-visible changes.
- Say in the description whether you tested on real hardware, and on which monitor. Do not paste unredacted hardware identifiers.

## Hardware reports

If you test a feature on a monitor, open a *Hardware report* issue. Redact device instance paths and serial numbers first.

## License

By contributing you agree that your contribution is licensed under the project's MIT License.
