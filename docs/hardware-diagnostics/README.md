# Hardware diagnostics

**Current hardware status (AOC2203 / 22B30HM23).** Verified on the real monitor: brightness, contrast and red gain. Green and blue gain, and input switching, are implemented but not verified on hardware (green and blue gain are unit-tested only). A color-preset write was rejected by the monitor with I2C error `0xC0262582`. No physical display-mode change (Sprint 5) and no profile application (Sprint 6) has been run on hardware. The sections below are written sprint by sprint; where an older "Known limitations" list disagrees with this paragraph or with "Final Sprint 4 hardware status", this paragraph and that table are current.

## Sprint 1: read-only discovery

Read-only discovery of physical monitors and their DDC/CI capabilities.
Discovery never writes to a monitor: `NativeMethods` declares no `SetVCPFeature`, `SaveCurrentSettings`
or display-configuration APIs, and `NativeLayoutTests` fails if one is added.
Sprint 2 added a separate, gated write path (see "Write layer" below).

## Regenerate the reports

```powershell
$env:AOC_HARDWARE_TESTS = '1'
dotnet test tests\AocControlCenter.Hardware.Tests --filter "FullyQualifiedName~HardwareIntegration"
Remove-Item Env:AOC_HARDWARE_TESTS
```

Without `AOC_HARDWARE_TESTS=1` the integration test is skipped, so a plain `dotnet test` never touches hardware.
Set `AOC_DIAG_OUTPUT` to write the files somewhere else. Files: `monitor-report.json`, `monitor-report.md`,
`supported-vcp-codes.json`, `discovery-log.txt`. They hold real results from the machine that ran the test. The copies published in this repository are sanitized: the Windows user name, the PnP device instance ID, the driver-slot number and diagnostic timestamps are replaced by placeholders (`<pnp-instance-id>`, `<driver-slot>`, `<timestamp-redacted>`, or `T+<seconds>s` in the log); a regenerated report contains the real values.

## How to read the results

| Field | Meaning |
|---|---|
| `Support = Supported` | The monitor's capabilities string lists the code. |
| `Support = Unsupported` | A valid capabilities string was obtained and does not list the code. |
| `Support = Unknown` | No usable capabilities string, so nothing can be said. The feature is **not** read. |
| `ReadStatus = Readable` | The monitor returned a consistent value. |
| `ReadStatus = Failed` | The native call failed (see `Error`). This is not evidence the feature is unsupported. |
| `ReadStatus = Unreadable` | The call succeeded but the data was inconsistent (for example current above maximum) and was not trusted. |
| `ReadStatus = NotAttempted` | Not a diagnostic target, or support was not confirmed. Listed codes are still preserved. |

## Limitations

- **Capabilities strings are self-reported.** Monitors may list codes they do not implement, omit codes they do, or return truncated strings. The parser reports problems in `Issues` and never invents codes.
- **Continuous vs non-continuous is inferred.** The Windows API returns only `MC_MOMENTARY` / `MC_SET_PARAMETER`. A feature is treated as non-continuous when the capabilities string lists values for it, otherwise by the provisional catalog. The maximum is not reported for non-continuous features.
- **Value names are provisional.** Input-source and color-preset names come from MCCS 2.x tables. Vendors deviate; the raw value is always reported next to the name.
- **Only eight target codes are read.** Other listed codes are preserved but never read, because some VCP codes are write-only or trigger actions.
- **Display association.** A `PHYSICAL_MONITOR` handle carries only a description (usually "Generic PnP Monitor"). The PnP device ID comes from `EnumDisplayDevices`. With one monitor per display the match is exact; with several, it is matched by index and marked `IndexBestEffort`.
- **`GetPhysicalMonitorDescription` is not declared.** The SDK has no such function; the description is the `szPhysicalMonitorDescription` field filled in by `GetPhysicalMonitorsFromHMONITOR`.
- **DDC/CI must be enabled on the monitor** (OSD setting), and the link must carry it. Some docks, KVMs, adapters and virtual displays block DDC/CI; the report then says `NotCompleted` or `Failed` instead of guessing.
- **Timing.** Fetching capabilities took about 1.3 s and each read about 60 ms on the test monitor. Failed calls are retried (default 3 attempts) with a delay.
- **Windows only.** On other systems the report is `NotCompleted` with the reason.

## Write layer (Sprint 2)

`MonitorSettingsWriter` can change **brightness (0x10) and contrast (0x12) only**. `WritableFeature` is a closed enum, so
callers cannot send arbitrary VCP codes. The only native write is `NativeWriteMethods.SetVCPFeature`, reached through
`IMonitorWriteNativeApi`; tests pin both to a single method and check that `MonitorDiagnosticService` cannot receive it.

Every write request goes through these checks, in order, and stops at the first failure:

1. A selector is given and matches exactly one monitor (index, hardware ID, display name). Ambiguity is rejected.
2. The capabilities string was fetched and lists the code with no discrete value list.
3. The current value reads back consistently and the maximum is above 0.
4. The requested value is not above the maximum.
5. Same value as now: nothing is written (`NoChange`). `DryRun` stops here too.
6. A snapshot of brightness and contrast is saved to disk. If that fails, nothing is written.
7. `SetVCPFeature` is called, then after a short delay the value is read back.

Results: `Applied` (read-back matches), `AppliedUnverified` (write accepted, read-back differs or failed), `WriteFailed`
(native error, with code), `Rejected` (with a reason), `NoChange`, `DryRun`. Nothing is rolled back automatically;
`RestoreAsync(snapshot)` puts the saved values back. Writes are serialized. Snapshots default to
`%LOCALAPPDATA%\AocControlCenter\snapshots`.

Not included: input source, RGB gain, color preset, volume, power, factory reset, and saving settings to the monitor.
Some monitors keep a changed value only until power-off; this layer never calls the vendor "save" command.

The real-hardware write test is skipped by default. It changes brightness by one step on monitor 0 and restores it:

```powershell
$env:AOC_HARDWARE_WRITE_TESTS = '1'
dotnet test tests\AocControlCenter.Hardware.Tests --filter "FullyQualifiedName~HardwareWriteIntegration"
Remove-Item Env:AOC_HARDWARE_WRITE_TESTS
```

## Desktop UI (Sprint 3)

`src/AocControlCenter.App` is the WPF shell (MVVM, dependency injection). Run it with:

```powershell
dotnet run --project src/AocControlCenter.App
```

**Pages:** Dashboard, Picture, Color, Display, Profiles, Diagnostics, Settings.

**Hardware path.** Views bind to view models. View models talk only to `IMonitorSession`. The session is the single place that
reaches the Sprint 2 `IMonitorSettingsWriter`, and it serializes discovery, writes and restore behind one semaphore.
Code-behind contains no hardware code (enforced by `ArchitectureTests`).

**Startup is read-only.** `App.OnStartup` loads preferences, shows the window, then runs discovery (reads only).
Nothing is written to the monitor, to the registry, or to Windows display settings at startup.

**Picture page.** Brightness and contrast sliders are debounced (450 ms after the last movement) and coalesced to the latest value.
A change is shown as done only when the writer returns `Applied` and the read-back matches. `AppliedUnverified`, `Rejected` and
`WriteFailed` are shown as such (localized reason plus the native error code in the details) and the slider returns to the last
confirmed value. "Restore original values" uses the snapshot taken before the first change of the session.

**Read-only pages.** Color (RGB gains, preset), Display (resolution, refresh rate, orientation via `EnumDisplaySettingsW`) and
Profiles (Gaming, Work, Night, Custom; the buttons are disabled) do not write anything.

**Disconnect / reconnect.** The session polls every 5 s while disconnected or in error, refreshes (debounced) on Windows display
changes, and rediscovers after a failed write. Controls disable while disconnected and re-enable with fresh values; reconnecting never writes.

**Languages.** English and Brazilian Portuguese through `Resources/Strings*.resx` and the `{loc:Loc Key}` markup extension.
Tests require identical key sets, every key used in XAML/C# to exist, and matching `{n}` placeholders. Switching language or theme
applies immediately. Preferences are stored in `%LOCALAPPDATA%\AocControlCenter\settings.json`.

**Settings.** Language (system / English / Português), theme (dark default / light / system), "Start with Windows"
(off by default; touches `HKCU\...\Run` only when the user flips it), version info.

### UI tests

```powershell
dotnet test tests/AocControlCenter.App.Tests
```

Besides view-model and session tests, `RenderTests` load the real `App.xaml`, show the real `MainWindow` off-screen with the real DI
graph and a scripted in-memory monitor, visit every page in both languages and both themes, and fail on any WPF binding error.
To save screenshots of every page: set `AOC_UI_SNAPSHOT_DIR` to a folder before running the tests.

### Known limitations (Sprint 3)

*Historical list, as of Sprint 3. Contrast and red gain were verified later; see "Final Sprint 4 hardware status".*

- Only brightness has been verified on real hardware; contrast uses the same path but has not been written on the monitor yet.
- The first detected monitor is used; there is no monitor picker.
- "Active profile" always shows "None" because profiles cannot be applied yet (superseded: profiles exist since Sprint 6).
- The monitor's own "save settings" command is not invoked.
- The Start-with-Windows toggle is unit-tested against a stub, not exercised against the live registry.

## Advanced controls and monitor selection (Sprint 4)

**Monitor selection.** Every physical monitor is listed with manufacturer, connector (HDMI/DVI/DisplayPort/VGA from the read-only
`QueryDisplayConfig`), resolution, Windows display name and hardware ID. A monitor is identified by **hardware ID + PnP device
instance + capabilities model** (AOC2203 / 22B30HM23); the display name (`\\.\DISPLAY11`) is informational and may change.
The identity is remembered in `%LOCALAPPDATA%\AocControlCenter\selected-monitor.json` (no personal data). Rules:

- With nothing remembered, a lone monitor is selected and remembered; with several, the user must choose. "The first one" is never used.
- A remembered monitor that is not connected is shown as absent. **No other monitor is substituted**; its controls are disabled
  and writes are rejected before they reach the writer. It reconnects by itself when it returns.
- Two monitors with the same hardware ID and device instance cannot be told apart: they are flagged and cannot be controlled.
- A different model behind the same hardware ID is reported as a mismatch, not silently accepted.

**RGB gains (0x16/0x18/0x1A)** use the same debounced, serialized, snapshot-first, read-back-verified path as brightness. Maximums come from
the monitor; a gain absent from the capabilities string shows as "Not supported".

**Color preset (0x14)** and **input source (0x60)** are discrete: the options are exactly the values the capabilities string lists
(nothing is hardcoded), a write of an unlisted value is rejected, and the current value is the low byte of the reply.
A preset write refreshes the page afterwards, because a preset can move the gains.

**Input switching** needs two explicit gates: the UI shows a confirmation dialog (the display may go blank or disconnect), and the writer
refuses unless `ConfirmInputSwitch` is set. It never happens automatically or at startup. After the command the result is reported only when
the monitor confirms it: read-back, otherwise polling for up to 25 s (`ConfirmedAfterReconnect`, `MismatchAfterReconnect` or `NoResponse`).
Restore never changes the input.

### Opt-in physical tests (prepared, not run by `dotnet test`)

Every physical-write test skips unless its own variable pair is set:

| Test | Variables |
|---|---|
| Contrast, one step | `AOC_HARDWARE_CONTRAST_TEST=1`, `AOC_HARDWARE_CONTRAST_CONFIRM=AOC2203` |
| One RGB gain, one step | `AOC_HARDWARE_RGB_TEST=1`, `AOC_HARDWARE_RGB_CONFIRM=AOC2203` |
| Color preset round trip | `AOC_HARDWARE_PRESET_TEST=1`, `AOC_HARDWARE_PRESET_CONFIRM=AOC2203` |
| Input switch round trip | `AOC_HARDWARE_INPUT_TEST=1`, `AOC_HARDWARE_INPUT_CONFIRM=SWITCH-INPUT-AOC2203` |

Each test finds the monitor by identity and requires exactly one match, saves and reloads a snapshot before writing, changes one value by
the smallest amount, reads it back, restores in a `finally` block, verifies the restoration with a fresh discovery, and checks that unrelated
features did not move. They need the user's separate authorization before anyone runs them.
The read-only `AOC_HARDWARE_TESTS=1` set also includes a check of the Windows connection query.

### Known limitations (Sprint 4)

*Historical list, written before the physical tests. Contrast and red gain were verified afterwards and the preset write was rejected; see "Final Sprint 4 hardware status" below.*

- Contrast, RGB, preset and input writes are covered by unit tests with a fake native layer only; none has been written on the real monitor (as of this list).
- Connector type and EDID name come from the active display path; a monitor that is not part of the desktop shows "Unknown".
- Hot-swapping to an identical second monitor (same hardware ID and instance) is not supported: it is refused as ambiguous.
- The input-switch recovery wait (25 s) is fixed; a monitor that takes longer ends in "no response" even if it later switches.
- Profiles still cannot be applied; the monitor's own "save settings" command is not invoked.

### Hardware limitation: color preset writes (VCP 0x14) on AOC2203 / 22B30HM23

On 2026-12-04 the opt-in preset test sent one write, `SetVCPFeature(0x14, 0x01)` (sRGB, a value the capabilities string lists), and Windows
returned **0xC0262582, `ERROR_GRAPHICS_I2C_ERROR_TRANSMITTING_DATA`**. A read-only discovery afterwards showed every value unchanged
(preset 0x0B / User 1, brightness 90, contrast 50, gains 54/46/43, input HDMI-1). The test was not repeated.

What was checked: the capabilities string `14(01 05 06 08 0B)` parses to exactly those five values; sRGB is MCCS value `0x01` and is passed
unmodified as `dwNewValue`; the same code path wrote contrast and the red gain successfully on this monitor. So the request was well formed and
valid; the monitor refused (or did not acknowledge) this command on the DDC/CI bus. Whether it refuses all preset changes, only sRGB, or only in
its current picture mode is **unknown** (only one write was attempted). Writes to 0x14 should therefore be treated as unreliable on this model.

How the app handles it:

- A preset is changed only after an explicit confirmation in the UI **and** with `ConfirmPresetChange` at the writer; without both nothing is sent.
  Restoring a snapshot counts as an explicit user action.
- The snapshot is saved before the attempt. A failed write is **never retried** (repeated writes to a NACKing monitor can wedge its DDC/CI engine).
- Errors 0xC0262580-0xC0262583 are classified as `WriteFailureKind.DeviceBus`. After such a failure the writer takes one read-only look at the
  preset and reports `ValueAfterFailure`; the UI then says the monitor refused the change and that the preset is unchanged (or that it could not be read).
- No success state is shown: `ReadBack` stays empty and the radio keeps pointing at the preset the monitor still reports.

### Final Sprint 4 hardware status (AOC2203 / 22B30HM23)

| Feature | Status |
|---|---|
| Brightness (0x10) | Physically verified |
| Contrast (0x12) | Physically verified |
| Red gain (0x16) | Physically verified |
| Green gain (0x18), blue gain (0x1A) | Not physically verified (same code path as red; unit-tested only) |
| Color preset (0x14) | Write rejected with I2C error 0xC0262582; see the limitation above |
| Input switching (0x60) | Implementation complete; physical verification deferred, the test was deliberately left unrun |

No further physical writes were made. Diagnostic reports and snapshots are preserved unchanged.


## Windows display management (Sprint 5)

The Display page reads every Windows display and can change resolution, refresh rate and orientation of one display at a time, always through a transactional workflow. Scaling is read-only. **No real display change was executed while building this sprint**; all behaviour is tested against fakes.

### Which Windows APIs and why

| Need | API | Why |
|---|---|---|
| Adapters and monitors | `EnumDisplayDevices` (existing provider) | Display name plus the monitor device path, which is the real identity (the GDI name `\.\DISPLAY11` can be renumbered). |
| Connector, exact refresh, scan type | `QueryDisplayConfig` + `DisplayConfigGetDeviceInfo` | Only source of the exact rational refresh rate (for example 60000/1001) and interlaced vs progressive. Read-only. |
| Current mode and listed modes | `EnumDisplaySettingsEx` (flags 0) | Returns only modes the display accepts; no raw modes. |
| Scaling | `GetDpiForMonitor` (effective DPI) under a thread-scoped per-monitor-v2 context | The app is system-DPI aware, so the thread context is raised temporarily and restored. |
| Validate | `ChangeDisplaySettingsEx` with `CDS_TEST` | Asks Windows if it would accept a mode; changes nothing. |
| Apply | `ChangeDisplaySettingsEx` flags 0 (temporary) then `CDS_UPDATEREGISTRY` on Keep | A crash or reboot during the countdown returns to the saved setting. |

`SetDisplayConfig` was evaluated and not used: it is stronger than needed (topology changes) and riskier. `ChangeDisplaySettingsEx` is the single write import, isolated in `NativeDisplayWriteMethods`, enforced by a reflection test. Only `DisplayConfigurationService` and `DisplayRecoveryService` hold `IDisplayWriteApi`.

### Safety workflow (every change)

1. Read the full configuration. 2. Validate against the display's own mode list (exact refresh comparison, scan type, depth). 3. `CDS_TEST`. 4. Save a recovery snapshot (one new file, never overwritten) and a pending marker; abort if that fails. 5. Re-check the display still exists. 6. Apply temporarily. 7. Read back and verify target and unrelated displays. 8. Start the confirmation countdown (15 s default, configurable on the service). 9. Keep (persist, verify, clear marker) or Revert, or automatic restore on timeout, disconnection, cancellation or application exit. Success is never reported before verification. If a restore fails, the page shows a prominent message with manual steps and the snapshot path, and the marker stays so the next start offers a manual restore. Nothing is applied at startup.

Snapshots: `%LOCALAPPDATA%\AocControlCenter\display-snapshots\display-*.json`, marker `pending-change.json`.

### Display discovery (read-only, this machine)

See [display-discovery.md](display-discovery.md): one active display, `\.\DISPLAY11`, AOC2203 / 22B30HM23 on an RTX 2070, 1920×1080, 100 % scaling, 104 listed modes. Windows reports the connection as DVI, while the monitor reports its active input as HDMI-1 (VCP 0x60 = 0x11); the two are not necessarily in conflict (for example a DVI-to-HDMI cable or adapter), and which one applies was not verified. 1280×960 lists 60, 75, 100, 119 and 120 Hz, so the CS2 candidate is 1280×960 at 120 Hz, discovered from Windows, not hardcoded. The candidate only fills the pickers; it is never applied automatically (profiles are Sprint 6).

### Opt-in tests

| Test | Variables | Effect |
|---|---|---|
| `DisplayRealMachineTests` | `AOC_HARDWARE_TESTS=1` | Read-only discovery; writes `display-discovery.md`. |
| `PhysicalDisplayChangeTests` | `AOC_HARDWARE_TESTS=1` and `AOC_PHYSICAL_DISPLAY_TESTS=1` | Would change the real display and revert. Needs separate authorization. **Not run.** |

### Known limitations (Sprint 5)

- `DEVMODE` lists whole Hz (119, 120); the exact rational for the current mode comes from the display path, but listed modes cannot distinguish 119.88 from 119.
- Orientation handling assumes drivers report `DEVMODE` size rotated with `dmDisplayOrientation`; not verified on hardware. Orientation is validated by `CDS_TEST`, not by a mode list.
- Resolution changes on multi-monitor setups may move neighbours; positions are not compared during verification, only mode and orientation.
- Hot-plug while the page is open is picked up on Refresh.
- Real application of changes is untested on hardware.

## Profiles and automation (Sprint 6)

Profiles coordinate Windows display settings (resolution, refresh rate, orientation) and monitor DDC/CI settings (brightness, contrast, red/green/blue gain). Earlier notes saying profiles "cannot be applied" describe Sprints 3 to 5 and are superseded here.

**Nothing in Sprint 6 was run against hardware.** No display mode was changed and no monitor value was written during development; every test uses fakes. Live display-mode application is **gated off by default** (`AppSettings.AllowProfileDisplayChanges`, shown as a switch on the Profiles page with a warning). While it is off, the display part of a profile is skipped and the result is reported as *applied partially*. Turn it on only after the Sprint 5 physical display test has been separately authorized and passed.

### Architecture

| Layer | Types |
|---|---|
| Core (no I/O) | `Profile`, `ProfileDisplaySettings`, `ProfileMonitorSettings` (no input-source or color-preset fields exist), `ProfileDocument`/`ProfileState`, `DefaultProfiles`, `ProfileValidator`, `ProfileCatalog`, `ProfileJson` (versioned, migrating), `ProfileExecutionResult`, `ProfileHistoryEntry`, `ProfileRecoverySnapshot`, `AutomationRule` |
| Infrastructure | `JsonProfileStore`, `JsonProfileHistoryStore`, `JsonProfileSnapshotStore`, `JsonAutomationStore` (temp file + rename; unreadable files are set aside, never overwritten) |
| App services | `ProfileApplicationService` (the transaction), `ProfileRestorationService`, `ProfileStateService`, `AutomationEngine`, `IProfileGate`, platform hooks `IAutomationClock`, `IRunningApplications`, `ISessionEvents`, `IFilePicker` |
| UI | `ProfilesViewModel` (cards, editor, confirmation, rules, history, errors) and `ProfilesView` |

Files live under `%LOCALAPPDATA%\AocControlCenter\`: `profiles\profiles.json` (`schemaVersion` 1; version 0 flat files are migrated; a newer version is refused and kept), `profiles\profile-state.json`, `profile-history\history.json` (200 entries), `profile-snapshots\profile-*.json` (one file per transaction, never overwritten), `automation\automation.json`.

### Built-in profiles

Gaming 1280×960 at 120 Hz Landscape (associated with `cs2.exe`), Work 1920×1080 at 120 Hz Landscape, Night brightness 25 % with the display mode left alone, Custom (empty). The 120 Hz values are requests: the validator accepts them only when Windows lists that mode for the display. Every setting is optional; unchecked means "leave unchanged".

### Transaction

Load and validate, resolve the monitor and its display by stable identity (hardware ID and display name, never position), validate against capabilities (unsupported or unreadable features, unlisted modes, disconnected monitor or display are rejected before anything changes), capture original values, **persist the recovery snapshot (if that fails nothing is changed)**, apply the display through the Sprint 5 service (its own `CDS_TEST`, snapshot, verification and Keep/Revert countdown), write each monitor value with read-back, wait for the display decision, and only then mark the profile active and write a history entry. On any failure, cancellation or a display that is not kept, the monitor values are restored (newest first) and a still-pending display change is reverted. Every restore failure is reported; if any restore fails the status is `RollbackIncomplete`, which is never shown as success, and the snapshot is kept for *Restore previous settings*. Green and blue gain are allowed only with a visible "not physically verified" warning; input source and color presets are never written by profiles.

### Automation

Triggers: app start, time of day (once per day per rule, not run late after 10 minutes, optional weekdays), Windows unlock (debounced), a watched application, app exit. All example rules ship **disabled**. One polling loop (30 s) exists only while an enabled time or application rule exists; the other triggers are event driven. A manual apply pauses automatic rules for 30 minutes (*Resume automation* clears it) and cancels an automatic run in progress. An already-active profile is skipped, and skips and conflicts are recorded in the history.

Counter-Strike 2 detection compares process **names** only (`Process.GetProcesses()`; no module access, hooks, window inspection or install-directory assumption), only for rules the user enabled, applies on the not-running to running transition, and on close restores the previous profile (or the saved settings) when the rule asks for it and the user did not pick another profile meanwhile.

### Tests

`ProfileTests` (catalog, validation, import/export, migration), `ProfileStoreTests` (real JSON stores in a temp folder), `ProfileTransactionTests` (success, gate, partial failure, rollback, incomplete rollback, snapshot failure, disconnections, cancellation, restore), `AutomationTests` (deterministic clock), `ProfilesViewModelTests`, and render tests for the Profiles page in both languages and themes. `CompositionTests`/`RenderTests` register in-memory profile stores so no test touches `%LOCALAPPDATA%` or lists processes.

### Known limitations (Sprint 6)

- Display-mode application from profiles is unverified on hardware and gated off by default.
- Built-in profile names and descriptions are stored in English with stable ids and translated only when shown (English / pt-BR, through `ProfileText`). A built-in profile the person renamed or re-described is shown exactly as stored, and saving an unchanged built-in profile never replaces its stored text with a translation.
- Tests redirect every default data folder to a temporary one (`AOC_CONTROL_CENTER_DATA`), so a store created without a path can never touch the real profiles, snapshots or settings.
- Rollback: if a display change was already kept and a later monitor write fails, the original Windows configuration is restored through a new confirmed change and the monitor values are restored independently; when either part cannot be restored the result is "rollback incomplete" and the recovery snapshot stays referenced for "Restore previous settings".
- Time rules use the local clock; a rule missed while the app was closed is not run late.
- Automation runs only while the app runs (no background service).
- Restoring a display from a profile snapshot goes through the same Keep/Revert confirmation.
