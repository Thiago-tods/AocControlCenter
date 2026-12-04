# Troubleshooting

## The monitor shows as "not connected" or controls are disabled

1. Turn **DDC/CI** on in the monitor's on-screen menu (usually under *Setup* or *Extra*).
2. Use the cable you normally use for video; DDC/CI travels over it. Some adapters, KVM switches and docks block it.
3. Click **Refresh** in the sidebar. The app also re-checks every few seconds.
4. Open **Diagnostics** and read the latest operations; they show the Windows error code.

The app never controls a different monitor in place of a missing one. If two identical monitors are connected, they cannot be told apart and neither is controlled.

## A setting did not change ("the monitor refused the change")

The monitor rejected the command or did not answer. The page keeps showing the value the monitor reports. Try once more; if it keeps failing, use the monitor's own menu. **Color presets**: on the AOC 22B30HM23 a preset write was rejected with I2C error `0xC0262582`. The app never retries a failed preset write automatically. Do not hammer the control: repeated failed writes can confuse a monitor's DDC/CI engine, and unplugging the monitor's power for a few seconds resets it.

## Input switching: the screen went black

That is expected when the monitor switches input. The app waits up to 25 seconds for the monitor to answer and then says confirmed, mismatch or no response. Use the monitor's own menu to go back. Input switching has not been physically verified.

## A Windows display change did not come back

Display changes always show a 15-second countdown and revert on their own if you do nothing. If a restore failed, the Display page shows manual steps and the snapshot path (`%LOCALAPPDATA%\AocControlCenter\display-snapshots`). To fix by hand: right-click the desktop → *Display settings* and pick the resolution and refresh rate you want (Windows also reverts an unconfirmed change after 15 seconds).

## A profile ended with "rollback incomplete"

Some part could not be put back. Read the message: it lists each part. Press **Restore previous settings** on the Profiles page (the recovery snapshot is kept for this), or set the values by hand. The snapshot file is in `%LOCALAPPDATA%\AocControlCenter\profile-snapshots`. Do not delete it until the monitor is back to what you want.

## A profile applied partially

The display part is skipped unless *Allow profiles to change the display mode* is on (it is off by default). This is intentional; see the [user guide](USER_GUIDE.md#profiles).

## "AOC Control Center is already running"

Only one copy can run. Look in the taskbar or the notification area, or end the process in Task Manager.

## Importing a profile file fails

The message names the reason: not a valid profile file, too large, made by a newer version, too many profiles, or an invalid value (for example a name over 60 characters or a program name that is a path). Nothing from a rejected file is imported. Export a profile from the app to see the expected format.

## The app crashed or showed an unexpected error

Unexpected errors appear on the **Diagnostics** page and a report is written to `%LOCALAPPDATA%\AocControlCenter\crash-reports\crash-*.txt` (the newest 20 are kept). A report contains the error, the app and Windows versions and the last log lines, with your user and computer names removed. **It is never sent anywhere.** If you report a problem, attach the file only if you are comfortable doing so.

## Resetting the app

Close the app, then rename `%LOCALAPPDATA%\AocControlCenter` (do not delete it if you may need your snapshots). The next start creates fresh defaults.

## Language or theme looks wrong

*Settings → Language / Theme*. "Windows default" follows the system language; only English and Português (Brasil) exist, anything else falls back to English.
