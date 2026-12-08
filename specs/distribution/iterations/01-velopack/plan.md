# Iteration 01 — Velopack distribution: plan

Spec: [spec](../../spec.md). Tests: [tests](../../tests.md). Written during `/afk`; decisions logged in `specs/afk-log.md`.

## Module

Distribution — Role: everything Velopack, PATH and release-source related; lives in `Sbx.Engine/Distribution/`.
- Holds: `UserPath` (user `PATH` entry add/remove over an `IUserPathStore`; the registry store broadcasts `WM_SETTINGCHANGE`), `Hooks` (install / uninstall hook bodies), `UpdateCheck` (24 h throttle, cache file, notice), `IReleaseSource` (Velopack `UpdateManager` adapter: installed?, current version, latest, download, apply), source choice (GitHub or the `SBX_UPDATE_SOURCE` folder).
- Depends on: Velopack NuGet; the engine's `DataFolder`, `SessionRegistry`.
- Must not depend on: CLI, TUI.
- Velopack's `VelopackApp.Build()...Run()` sits in `Program.RunCli` — after the container-init dispatch (C9).

Background check: a detached hidden `sbx _update-check` process — a quick command (`list`) exits before an in-process task could finish; the child outlives it.

## Phases (tests first; commit each)

1. Data folder default `sbx-data` (E79).
2. Versions: `Directory.Build.props` `SbxMinorVersion` + `.0-dev`; `sbx --version` (C11); `package.py --version`.
3. Hidden `install` / `uninstall` (C10); `uninstall` next-step text (C14).
4. Pending install step in `PrepareStart` (E95, E96); CLI `finishing sbx setup...`; TUI: Welcome and Uninstall removed, pending step on launch (T41–T43, T45, L6); retire E58's "not installed", T1–T3, T39, L1.
5. Velopack package; `UserPath`, `Hooks` (E91–E94); wire `VelopackApp` in `Program`.
6. Update check (E80–E86), `_update-check` child, notice in the CLI (C12) and the TUI footer (T44).
7. `sbx update` (E87–E90, C13).
8. `tools/release.py` + `tools/tests/` (R1–R6); `vpk` in `.config/dotnet-tools.json`.
9. Installer system tests S79–S85; existing-test changes (S2, S15, S64); docs via `/docs-update`.

## Defaults taken

- C15 (hook dispatch) not unit-tested — Velopack's `Run()` exits the process; S79/S85 cover it.
- Velopack and `vpk` pinned to the newest stable on nuget.org at implementation time, same version.
