# User guide

AOC Control Center 1.0.0 controls an AOC 22B30HM23 monitor over DDC/CI and manages Windows display modes. This guide explains every page. For what has and has not been verified on real hardware, read [HARDWARE_COMPATIBILITY.md](HARDWARE_COMPATIBILITY.md) first.

## Before you start

- Turn **DDC/CI** on in the monitor's own on-screen menu, otherwise no setting can be read or changed.
- Starting the app only **reads** the monitor. Nothing is written until you change a control, apply a profile, or run a rule you enabled yourself.
- Only one copy of the app can run at a time.

## The window

The left column shows the selected monitor, its connection state and a **Refresh** button, then the pages: **Dashboard, Picture, Color, Input, Display, Profiles, Diagnostics, Settings**. If no monitor answers, every control is disabled and the page says so; the app checks again every few seconds and reconnects by itself. Reconnecting never writes anything.

If several monitors are connected, choose one in the selector. The app never silently picks "the first one". A remembered monitor that is unplugged is shown as absent and no other monitor is controlled in its place.

## Dashboard

A read-only summary of the connected monitor and its state. Nothing on this page writes anything.

## Picture

**Brightness** and **Contrast** sliders. Moving a slider sends one write after you pause; the app reads the value back and shows the confirmed value, or an error. Before the first change of a session the app saves a snapshot of the current values; **Restore original values** puts them back. Both controls are physically verified on the AOC 22B30HM23.

## Color

- **Red, green and blue gain** sliders (shown only when the monitor reports the gain as supported). *Red gain is physically verified. Green and blue gain are unit-tested only and have not been tried on the real monitor.*
- **Color preset** list: exactly the presets the monitor reports. *A preset write was rejected by this monitor (I2C error 0xC0262582) and was never retried. If the monitor refuses, the page says the preset is unchanged. Treat presets as unreliable on this model.* A preset change asks for confirmation first.

## Input

Choose an input source. A confirmation dialog warns that the screen may go blank or switch to another connected computer. The app reports success only after the monitor confirms the new input (it can take up to 25 seconds). *Input switching is implemented but has not been physically verified.* Profiles and restores never change the input.

## Display

Windows resolution, refresh rate and orientation of one display. Only modes Windows itself lists are offered. Every change follows the same steps: validate, test with Windows, save a recovery snapshot, apply temporarily, verify, then show a countdown (15 seconds). Press **Keep** to make it permanent or **Revert**; if you do nothing, or the display disconnects, or the app closes, the previous mode comes back. If a restore ever fails, the page shows manual steps and the snapshot location. Scaling is shown but never changed. *Display changes are implemented but have not been run on real hardware.*

## Profiles

Four built-in profiles (stable identity, translated names): **Gaming** (1280×960 at 120 Hz, linked to cs2.exe), **Work** (1920×1080 at 120 Hz), **Night** (brightness 25 %, display mode unchanged) and **Custom** (empty). Each card can **Apply, Edit, Duplicate, Export, Delete**. **New profile** and **Import** create more; **Restore defaults** puts the four built-ins back and keeps yours.

- Every setting has a "change" switch; unchecked means *leave unchanged*. Profiles never change the input source or color preset.
- Applying saves a recovery snapshot first, writes each value with read-back, and, if anything fails, puts everything back. The result tells you exactly what happened. If anything cannot be restored it says **rollback incomplete** and keeps the snapshot for **Restore previous settings**.
- **Allow profiles to change the display mode** is **off by default**. While off, a profile applies only its monitor settings and the display part is skipped (shown as *applied partially*). Turn it on only if you accept that display changes from profiles are unverified on hardware.
- **Import** reads a profile file (JSON) from disk. Files are validated and size-limited, never executed, and a bad file changes nothing. Imported profiles always get new identities and unique names.
- **Automation** rules: time of day, application running (for example cs2.exe), app start, Windows unlock, app exit. The examples ship **disabled**. Applying a profile by hand pauses automatic rules for 30 minutes (**Resume automation** clears the pause). Rules run only while the app is running.
- **History** lists the last 50 applications with their result.

## Diagnostics

Monitor identity, the capabilities string, VCP codes, and the list of recent operations and errors (including unexpected errors, each with the path of its crash report).

## Settings

- **Language**: Windows default, English or Português (Brasil). Applied immediately.
- **Theme**: Dark (default), Light or Match Windows.
- **Start with Windows**: off by default. Even when on, starting only reads the monitor.
- **About**: version, .NET runtime, Windows version, data folder, crash report folder and the hardware verification summary.

## Where your data lives

`%LOCALAPPDATA%\AocControlCenter\` holds `settings.json`, `selected-monitor.json`, `profiles\`, `snapshots\`, `display-snapshots\`, `profile-snapshots\` and `crash-reports\`. Installing, upgrading and uninstalling never delete this folder. Snapshots are never overwritten. Delete the folder yourself only if you no longer need your profiles and recovery snapshots.

## Privacy

The app has no network code: it never uploads anything, checks for updates or contacts a server. Crash reports are saved on your computer only, with user and machine names removed; share one only if you choose to.
