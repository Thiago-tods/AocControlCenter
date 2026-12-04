# Monitor hardware diagnostic report

Read-only discovery. No monitor setting was written.

- **Status:** Completed — All steps succeeded for every monitor.
- **Started (UTC):** <timestamp-redacted>
- **Completed (UTC):** <timestamp-redacted>
- **OS:** Microsoft Windows 10.0.26200 (X64)
- **Runtime:** .NET 10.0.15
- **Display monitors (HMONITOR):** 1
- **Physical monitors:** 1

## Monitor 0: Generic PnP Monitor

- **Device string:** Generic PnP Monitor
- **Hardware ID:** AOC2203
- **Device ID:** MONITOR\AOC2203\{4d36e96e-e325-11ce-bfc1-08002be10318}\<driver-slot>
- **Display:** \\.\DISPLAY11 (1920x1080 at 0,0), primary
- **Adapter:** NVIDIA GeForce RTX 2070
- **Association:** Exact (monitor 1 of 1 on this display)
- **Inspected (UTC):** <timestamp-redacted> → <timestamp-redacted>

### Capabilities

- **Fetch:** Succeeded after 1 attempt(s)
- **Protocol:** monitor
- **Type:** LCD
- **Model:** 22B30HM23
- **MCCS version:** 2.2
- **Commands:** 01 02 03 07 0C F3
- **Other groups:** asset_eep, mpu_ver, mswhql

Raw string:

```
(vcp(02 04 05 08 10 12 14(01 05 06 08 0B) 16 18 1A 52 60(01 11) 86(02 05) C8 C9 CC(01 02 03 04 05 06 07 09 0A 0B 0C 0D 0E 12 14 16 1E 24) B6 DF C6 DC(00 0B 0C 0D 0E 0F 10) D6(01 04) ED F8)prot(monitor)type(LCD)cmds(01 02 03 07 0C F3)mccs_ver(2.2)asset_eep(64)mpu_ver(1.00)model(22B30HM23)mswhql(1))
```

### Features

| VCP | Name | Support | Read | Kind | Current | Max | Supported values | Note / error |
|---|---|---|---|---|---|---|---|---|
| 0x02 | Unknown | Supported | NotAttempted | Unknown |  |  |  | Listed by the monitor but not a diagnostic target; preserved, not read. |
| 0x04 | Unknown | Supported | NotAttempted | Unknown |  |  |  | Listed by the monitor but not a diagnostic target; preserved, not read. |
| 0x05 | Unknown | Supported | NotAttempted | Unknown |  |  |  | Listed by the monitor but not a diagnostic target; preserved, not read. |
| 0x08 | Unknown | Supported | NotAttempted | Unknown |  |  |  | Listed by the monitor but not a diagnostic target; preserved, not read. |
| 0x10 | Brightness | Supported | Readable | Continuous | 90 | 100 |  |  |
| 0x12 | Contrast | Supported | Readable | Continuous | 50 | 100 |  |  |
| 0x14 | Color preset | Supported | Readable | NonContinuous | 11 (User 1) |  | 0x01 (sRGB), 0x05 (6500 K), 0x06 (7500 K), 0x08 (9300 K), 0x0B (User 1) |  |
| 0x16 | Red gain | Supported | Readable | Continuous | 54 | 100 |  |  |
| 0x18 | Green gain | Supported | Readable | Continuous | 46 | 100 |  |  |
| 0x1A | Blue gain | Supported | Readable | Continuous | 43 | 100 |  |  |
| 0x52 | Unknown | Supported | NotAttempted | Unknown |  |  |  | Listed by the monitor but not a diagnostic target; preserved, not read. |
| 0x60 | Input source | Supported | Readable | NonContinuous | 17 (HDMI-1) |  | 0x01 (VGA-1), 0x11 (HDMI-1) |  |
| 0x62 | Audio volume | Unsupported | NotAttempted | Continuous |  |  |  | Not listed in the monitor's capabilities string; not read. |
| 0x86 | Unknown | Supported | NotAttempted | NonContinuous |  |  | 0x02, 0x05 | Listed by the monitor but not a diagnostic target; preserved, not read. |
| 0xB6 | Unknown | Supported | NotAttempted | Unknown |  |  |  | Listed by the monitor but not a diagnostic target; preserved, not read. |
| 0xC6 | Unknown | Supported | NotAttempted | Unknown |  |  |  | Listed by the monitor but not a diagnostic target; preserved, not read. |
| 0xC8 | Unknown | Supported | NotAttempted | Unknown |  |  |  | Listed by the monitor but not a diagnostic target; preserved, not read. |
| 0xC9 | Unknown | Supported | NotAttempted | Unknown |  |  |  | Listed by the monitor but not a diagnostic target; preserved, not read. |
| 0xCC | Unknown | Supported | NotAttempted | NonContinuous |  |  | 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x12, 0x14, 0x16, 0x1E, 0x24 | Listed by the monitor but not a diagnostic target; preserved, not read. |
| 0xD6 | Unknown | Supported | NotAttempted | NonContinuous |  |  | 0x01, 0x04 | Listed by the monitor but not a diagnostic target; preserved, not read. |
| 0xDC | Unknown | Supported | NotAttempted | NonContinuous |  |  | 0x00, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10 | Listed by the monitor but not a diagnostic target; preserved, not read. |
| 0xDF | Unknown | Supported | NotAttempted | Unknown |  |  |  | Listed by the monitor but not a diagnostic target; preserved, not read. |
| 0xED | Unknown | Supported | NotAttempted | Unknown |  |  |  | Listed by the monitor but not a diagnostic target; preserved, not read. |
| 0xF8 | Unknown | Supported | NotAttempted | Unknown |  |  |  | Listed by the monitor but not a diagnostic target; preserved, not read. |

## Windows display devices

- `\\.\DISPLAY11` — NVIDIA GeForce RTX 2070 (primary)
  - `\\.\DISPLAY11\Monitor0` Generic PnP Monitor — `MONITOR\AOC2203\{4d36e96e-e325-11ce-bfc1-08002be10318}\<driver-slot>`
