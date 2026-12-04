# Hardware compatibility report (v1.0.0)

**Monitor tested:** AOC 22B30HM23 (hardware ID AOC2203), Windows display `\\.\DISPLAY11`, on an NVIDIA GeForce RTX 2070 (Windows reports the connection as **DVI**, while the monitor reports its active input as HDMI-1; the two are not necessarily in conflict, for example with a DVI-to-HDMI cable or adapter, and which one applies was not verified), 1920×1080, 100 % scaling, 104 listed display modes. This is the only monitor and the only graphics card the software has ever run against. The same facts are recorded machine-readably in [hardware-status.json](hardware-status.json) and in every `release-manifest.json`.

"Physically verified" means a real write was sent to the real monitor and the value was read back. "Implemented, not physically verified" means the code exists and passes automated tests against fakes, but **no one has run it on the monitor**. The two must not be confused.

## 1. Physically verified features

| Feature | VCP | Result |
|---|---|---|
| Brightness | 0x10 | Written and read back on the real monitor; restored to the original value |
| Contrast | 0x12 | Written and read back on the real monitor; restored to the original value |
| Red gain | 0x16 | Written and read back on the real monitor; restored to the original value |

## 2. Implemented but not physically verified

| Feature | VCP / API | What exists | What is missing |
|---|---|---|---|
| Green gain | 0x18 | Same code path as red gain; unit-tested | Never written on the monitor |
| Blue gain | 0x1A | Same code path as red gain; unit-tested | Never written on the monitor |
| Input switching | 0x60 | Confirmation dialog, two safety gates, post-switch confirmation logic; unit-tested | The opt-in physical test was deliberately left unrun |
| Windows display changes | `ChangeDisplaySettingsEx` | Resolution, refresh rate, orientation with validation, snapshot, Keep/Revert countdown and recovery; tested against fakes | The opt-in physical display test (`PhysicalDisplayChangeTests`) has **not been run**; no real display change was ever made by this software |
| Profile display changes | same | Profiles can apply display modes through the above | Off by default; depends on the unverified display changes |
| Profile automation (time, application, startup, unlock, exit) | n/a | Deterministic tests with a manual clock | Not exercised against a live game or session |

## 3. Known hardware limitations

| Limitation | Detail |
|---|---|
| **Color preset write rejected** | On 2026-12-04 one write `SetVCPFeature(0x14, 0x01)` (sRGB, a value the monitor's capabilities string lists) failed with Windows error **0xC0262582** (`ERROR_GRAPHICS_I2C_ERROR_TRANSMITTING_DATA`). A read-only discovery afterwards showed every value unchanged. The write was **not retried**. The request was well formed (the same code path wrote contrast and red gain), so the monitor refused or did not acknowledge it. Whether it refuses all presets, only sRGB, or only in its current picture mode is **unknown**. Treat color preset changes as unreliable on this model; the app reports a failure honestly and never shows success for a rejected write. |
| One model only | Behaviour on other AOC or non-AOC monitors is unknown. The identity check (hardware ID, PnP instance, capabilities model) refuses a mismatch rather than guessing. |
| Identical twins | Two monitors with the same hardware ID and instance cannot be told apart; they are flagged and neither is controlled. |
| DDC/CI required | DDC/CI must be enabled in the monitor menu; some adapters, docks and KVMs block it. |
| Save settings | The monitor's own "save settings" command is not sent; values written over DDC/CI follow the monitor's own persistence. |
| Input recovery wait | Input switching waits 25 s for the monitor; a slower monitor ends as "no response" even if it later switches. |

## Capabilities reported by the monitor

MCCS 2.2; features `10`, `12`, `14` (values 01 05 06 08 0B), `16`, `18`, `1A`, `60` and others as listed in [hardware-diagnostics/supported-vcp-codes.json](hardware-diagnostics/supported-vcp-codes.json). Supported-by-capabilities does not mean verified: only the three features in section 1 have been exercised.

## How verification was done

Read-only discovery reports are in [hardware-diagnostics/](hardware-diagnostics/). Physical writes were performed one at a time with a snapshot saved first, a read-back, and a restore; each was separately authorized. No further physical writes were made for the release. The release build and `dotnet test` never run physical tests: they require explicit environment variables (`AOC_HARDWARE_*`, `AOC_PHYSICAL_DISPLAY_TESTS`) and a confirmation value.

## Outstanding hardware verification

1. Green and blue gain (one small step each, restored).
2. Input switching round trip (needs a second input source connected).
3. `PhysicalDisplayChangeTests`: a real resolution/refresh-rate/orientation change with Keep and Revert.
4. Profile display changes, after item 3.
5. Whether any color preset can be written, and under what picture mode.

Each needs the owner's separate authorization before it is run.

## Published diagnostic files and screenshots

The read-only reports in [hardware-diagnostics/](hardware-diagnostics/) and the screenshots [Settings](images/en-dark-Settings.png) and [Diagnostics](images/en-dark-Diagnostics.png) are published in sanitized form, so that they describe the hardware without identifying the machine.

**Kept:** the GPU model, the monitor model, the display name (for example `\\.\DISPLAY11`), and the Windows version and build.

**Redacted:** the Windows user name, the PnP device instance ID, the driver-slot number at the end of the monitor device ID and registry key, and wall-clock diagnostic timestamps.

| File | What differs from the raw output |
|---|---|
| [hardware-diagnostics/discovery-log.txt](hardware-diagnostics/discovery-log.txt) | Each timestamp is replaced by `T+<seconds>s`, the offset from the first line, so the timing information is kept |
| [hardware-diagnostics/display-discovery.md](hardware-diagnostics/display-discovery.md) | The PnP instance ID is `<pnp-instance-id>` and the "Generated" time is `<timestamp-redacted>`; the connection line adds that the monitor itself reports its active input as HDMI-1 |
| [hardware-diagnostics/monitor-report.json](hardware-diagnostics/monitor-report.json), [monitor-report.md](hardware-diagnostics/monitor-report.md) | The driver slot is `<driver-slot>`; the start, completion and inspection timestamps are `<timestamp-redacted>` |
| [hardware-diagnostics/supported-vcp-codes.json](hardware-diagnostics/supported-vcp-codes.json) | The generation timestamp is `<timestamp-redacted>` |
| [hardware-diagnostics/README.md](hardware-diagnostics/README.md) | No personal data was involved. It opens with a current-status paragraph, marks the older sprint-by-sprint limitation lists as historical, and explains the placeholders. It mentions the calendar date of the colour-preset test (2026-12-04, not a time of day), which is kept as engineering context |
| [images/en-dark-Settings.png](images/en-dark-Settings.png) | The Data folder and Crash reports values (they showed the Windows user name) are covered by a solid fill labelled `[local path redacted]`; the empty margin was cropped |
| [images/en-dark-Diagnostics.png](images/en-dark-Diagnostics.png) | The Device ID is redrawn without the driver slot; the empty margin was cropped |

**The screenshots are simulated.** All screenshots in this repository are rendered by the automated UI tests from a fake monitor, so values such as `2560 × 1440` and `\\.\DISPLAY1` are test data and differ from the real readings in the diagnostic files (1920 × 1080 on `\\.\DISPLAY11`). They show what the interface looks like, not what the real monitor reported.

Regenerating the reports (see [hardware-diagnostics/README.md](hardware-diagnostics/README.md)) writes the real, unredacted values. Review a regenerated file for the items above before committing it.
