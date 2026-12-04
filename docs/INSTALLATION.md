# Installation

## Requirements

Windows 10 or Windows 11, 64-bit (x64). The .NET runtime is included. No administrator rights are needed.

## Verify the download

Each release lists the SHA-256 of every file in `SHA256SUMS.txt` and `release-manifest.json`.

```powershell
Get-FileHash .\AOCControlCenter-1.0.0-win-x64-setup.exe -Algorithm SHA256
```

The value must match the one in `SHA256SUMS.txt`. **The v1.0.0 files are not code-signed** (no certificate has been obtained), so Windows SmartScreen may show "Windows protected your PC" and an unknown publisher. The checksum is the way to check the file is the one that was released. See [SECURITY.md](SECURITY.md#code-signing).

## Installer (recommended)

1. Run `AOCControlCenter-1.0.0-win-x64-setup.exe`. It installs for your user account only and does not ask for administrator rights. (The setup dialog offers an all-users install if you prefer; that one asks for elevation.)
2. Choose the language, read the notice, pick the installation folder (default `%LOCALAPPDATA%\Programs\AOC Control Center`).
3. Optionally tick **Create a desktop shortcut**. A Start Menu shortcut is always created.
4. The installer does **not** add the app to Windows startup. If you want that, use *Settings → Start with Windows* inside the app.

Silent install for scripts: `setup.exe /VERYSILENT /CURRENTUSER /DIR="C:\Tools\AOC" /LOG="install.log"`.

## Portable build

Unzip `AOCControlCenter-1.0.0-win-x64-portable.zip` anywhere and run `AocControlCenter.exe`. It writes nothing outside your data folder and creates no registry entries. Do not run it at the same time as an installed copy (only one instance can run).

## Upgrading

Manual in v1.0.0: download the newer installer and run it. It installs over the existing copy in the same folder, keeps your profiles, settings and snapshots, and closes a running copy of the app first (it asks you). The installer **refuses to install an older version over a newer one**. There is no automatic updater: the app never contacts a server.

Version numbers follow [semantic versioning](https://semver.org). Within one major version (1.x) your data files stay readable; a new major version states in its release notes whether data is migrated and keeps the previous files first. See [RELEASE_PROCESS.md](RELEASE_PROCESS.md#update-strategy).

## Uninstalling

*Settings → Apps → AOC Control Center → Uninstall*, or the **Uninstall** Start Menu entry. Program files and shortcuts are removed. **Your data is kept on purpose**: `%LOCALAPPDATA%\AocControlCenter\` (profiles, settings, recovery snapshots, crash reports) is never deleted by the uninstaller, so a recovery snapshot is never lost silently. Delete that folder yourself when you no longer need it.

## Installation errors

| Message | Meaning and fix |
|---|---|
| "A newer version … is already installed" | You ran an older installer. Keep the newer version, or uninstall it first. Your data is kept either way. |
| Setup says the program is running | Close AOC Control Center and click Retry, or let Setup close it. |
| "Access denied" on the folder | You chose a folder you cannot write to. Pick a folder under your user profile, or choose the all-users install. |
| SmartScreen warning | Expected for an unsigned build. Check the SHA-256 first, then choose *More info → Run anyway*. |
| Windows 7/8 or 32-bit | Not supported. |

Setup writes a log when started with `/LOG="file"`; attach it when reporting a problem.
