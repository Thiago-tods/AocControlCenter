# Changelog

All notable changes are recorded here. The format follows [Keep a Changelog](https://keepachangelog.com/) and the project uses [Semantic Versioning](https://semver.org/).

## [1.0.0] - 2026-12-04

First release. Windows 10/11 x64, self-contained (.NET 10 included).

### Hardware status

- **Physically verified** on an AOC 22B30HM23: brightness, contrast, red gain.
- **Implemented, not physically verified:** green gain, blue gain, input switching, Windows display changes (resolution, refresh rate, orientation), profile display changes (off by default).
- **Known limitation:** a color preset write was rejected by the monitor with I2C error 0xC0262582 and was not retried.

### Added

- Dashboard, Picture, Color, Input, Display, Profiles, Diagnostics and Settings pages; English and Brazilian Portuguese; dark and light themes.
- Monitor discovery and selection by stable identity, DDC/CI read and gated write paths with read-back verification and snapshots.
- Windows display management with validation, recovery snapshots and a Keep/Revert countdown.
- Profiles (Gaming, Work, Night, Custom) with a transactional apply, rollback, history, import/export, and optional automation rules (all disabled by default).
- Release packaging: self-contained win-x64 publish, Inno Setup installer (per-user, no elevation, no startup entry, upgrade-aware, never deletes user data), portable zip, SHA-256 checksums, release manifest.
- Application identity: icon, executable metadata, About information, version 1.0.0.
- Safe crash reporting: local text reports with user and machine names removed; nothing is uploaded. Single-instance guard, bounded shutdown, package `--self-check`.
- Semantic version comparison and release manifest validation (manual updates only).

### Changed

- Built-in profile names and descriptions are translated for display only; stored text and ids are unchanged. Duplicating a built-in profile now names the copy in the current language ("Jogos (cópia)").
- Profile validation and import errors are shown in the current language.

### Security

- Imported profile files are size-, depth- and count-limited and validated field by field; they cannot start programs.
- Native libraries are loaded from System32 only.
- No known vulnerabilities in the NuGet dependencies.

### Known limitations

See the README. Not code-signed; manual updates; one monitor model tested; the Sprint 5 physical display tests have not been run.
