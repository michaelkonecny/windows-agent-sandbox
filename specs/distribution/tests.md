# Tests — Distribution

Tests for [the distribution spec](spec.md). IDs continue the numbering of `specs/tests.md` (`S`, `E`, `C`) and `specs/tui/tests.md` (`T`, `L`); new here: `R` release script, `M` manual. IDs are stable; retired IDs are not reused.

Tags as in `specs/tests.md`: `[integration]`, `[system]`, untagged = pure logic, fakes only. New: `[installer]` — installer system test (see Installer system tests).

Fakes:
- Release source — in-memory: latest version, download (records calls, can be scripted to hang or throw).
- Updater — records `WaitExitThenApplyUpdates` calls and their flags.
- User `PATH` store — in-memory value of `HKCU\Environment\Path`; records writes.
- Clock — for the 24 h throttle.

Rules:
- Name each test after the behaviour it checks; never cite source line numbers.
- Use the spec's wording verbatim for messages — a test fails if the wording drifts.

## `Sbx.Engine.Tests`

### Update check

- E80. No `update-check.json` → a check runs; result written (check time, latest version).
- E81. Last check under 24 h ago (fake clock) → no check; over 24 h → a check runs.
- E82. Cached latest newer than the running version → notice `sbx <new> is available (you have <current>) - run 'sbx update'`; equal or older → none.
- E83. Source throws or hangs past the timeout → no notice, no exception, the command's result unchanged; the failure is logged; the check time is still written (no retry storm).
- E84. `SBX_NO_UPDATE_CHECK=1` → no check, no notice. Not installed by Setup → no check, no notice. The source can't tell whether it's installed (throws) → treated as not installed; no command fails.
- E85. `SBX_UPDATE_SOURCE` set → the local-folder source is used, not GitHub; unset → GitHub, `michaelkonecny/windows-agent-sandbox`, pre-releases excluded.
- E86. `SBX_DATA` set → `update-check.json` under it.

### Update

- E87. Newest already running → result "up to date"; no download, no updater call.
- E88. A session running (any sandbox) → refused with `<n> sessions running - end them first (sbx stop, or exit the shells)`; no download.
- E89. Newer release, no sessions → download, then `WaitExitThenApplyUpdates` silent, no restart. Deltas off: the Velopack source's options set `MaximumDeltasBeforeFallback` below 0. Source unreachable (check or download throws) → refused with `can't reach the release source: <reason>`.
- E90. Not installed by Setup → refused with `this sbx wasn't installed by sbx-win-Setup.exe - update it the way you installed it`.

### Hooks

- E91. Install hook: `PATH` store without the entry → `<install root>\current` appended; already there (case ignored, trailing `\` ignored) → unchanged. Other entries untouched.
- E92. Install hook runs the install step; the step throwing (e.g. `NotSupportedHost`) → logged, hook still returns success.
- E93. Uninstall hook: removes every sandbox (as `RemoveAll`), deletes the data folder, removes the `PATH` entry only — other entries untouched.
- E94. [integration] Uninstall hook with a profile holding an `@profile` junction to a host folder → the junction removed, the host folder's files intact.

### Install step on first use

- E95. `PrepareStart` with the install step pending (marker missing, or `post-install.bat` present) → runs it, then continues; reports that it ran (CLI prints `finishing sbx setup...`). Replaces the "not installed" refusal in E58.
- E96. Pending install step on an unsupported host → `NotSupportedHost`, as E58's platform refusal.

### Data folder

- E79 (changed in `specs/tests.md`): default `%LOCALAPPDATA%\sbx-data`.

## `Sbx.Tests`

### CLI

- C10. `sbx --help` lists `update`, not `install` / `uninstall`; `sbx install` and `sbx uninstall` still run (C1).
- C11. `sbx --version` prints the assembly's version; a dev build prints `<MAJOR.MINOR>.0-dev`.
- C12. `sbx start`, `list`, `status` print the update notice on stderr when the engine reports one; `start` prints it before the session. Other commands never do.
- C13. `sbx update` outputs: `sbx <v> is up to date` exit 0; refusal → `error: ...` exit 1; success → `updating sbx <a> -> <b>`, progress, `sbx <b> is installed - run sbx again to use it`, exit 0.
- C14. `sbx uninstall` installed by Setup → ends with `to remove sbx itself: Settings > Apps > sbx > Uninstall`; otherwise names the install folder to delete.
- C15. `--veloapp-install|updated|obsolete|uninstall <version>` → the matching hook runs, exit 0, nothing on stdout. Not dispatched for `_container-init` — C9 still holds (Velopack not loaded either).

### TUI

- T41. Install step pending at launch → progress line `finishing sbx setup...` → main screen; replaces T1.
- T42. Pending install step with missing-shell warnings → warnings dialog; Enter dismisses → main screen; replaces T2.
- T43. Pending install step refused (unsupported host) → one-line dialog; Enter → main screen; replaces T3.
- T44. Update notice from the engine → shown in the footer naming `sbx update`; none → no notice.
- T45. sbx settings → `Remove all sandboxes` and the text `To uninstall sbx: Settings > Apps > sbx`; no Uninstall action; replaces T39.

### Layout

- L6. Main screen with the update notice; sbx settings without Uninstall (replaces L5's sbx settings); L1 (Welcome) retired.

## Release script — `tools/tests/` (Python `unittest`, stdlib, no network)

GitHub and `vpk` calls go through one function each, replaced in the tests; git checks run against temporary repos.

- R1. `--publish` with uncommitted changes → refused, nothing built.
- R2. `--publish` with `HEAD` not on `origin` (local commit not pushed) → refused.
- R3. `--publish` with `--pack-id` other than `sbx` → refused.
- R4. `vpk pack` command line: `--packId <id>` (default `sbx`), `--packTitle sbx`, `--packVersion <v>`, `--mainExe sbx.exe`, `--noPortable`, `--runtime win10.0.26100-x64`, `--delta none`, `--shortcuts StartMenuRoot`, `--packDir` the staged folder, `--outputDir` the `--out` folder.
- R5. `--version` given → no version lookup; the build gets that version. Never `vpk download` (no delta base needed).
- R6. Without `--publish` → no `vpk upload`; with it → `vpk upload github --publish --tag v<v> --releaseName "sbx <v>" --targetCommitish <HEAD sha>`.

## Installer system tests — `Sbx.SystemTests`

Harness:
- Opt-in: skip unless `SBX_INSTALLER_TESTS=1`; the skip message and the suite's README say they add a temporary `sbx-systest` Apps entry and user `PATH` entry, removed at the end.
- Build: `tools/release.py --pack-id sbx-systest --version 0.0.1 --out <temp>`, then `0.0.2` into the same folder. Needs the Git bundle; skip naming it when missing.
- Install: `<temp>\sbx-systest-win-Setup.exe --silent` (name as `vpk` produces it); install root `%LOCALAPPDATA%\sbx-systest\`.
- Every `sbx` run: `SBX_DATA` = `%LOCALAPPDATA%\sbxinst`, `SBX_UPDATE_SOURCE` = the temp release folder.
- Finalizer, even after failures: `Update.exe uninstall --silent` if the root still exists, then remove any leftover `sbx-systest` `PATH` entry and Apps registry key, delete `%LOCALAPPDATA%\sbxinst`.
- Skip on an unsupported host, naming the requirement.

Tests (in order, one fixture):
- S79. [installer] Silent install → `%LOCALAPPDATA%\sbx-systest\current\sbx.exe` exists; user `PATH` has `...\sbx-systest\current` once; Apps entry `sbx` exists; `sbx --version` = `0.0.1`; install marker written (the install hook ran the install step).
- S80. [installer] Setup again → `PATH` entry still once; `sbx --version` = `0.0.1`.
- S81. [installer] `sbx list` with `update-check.json` removed → within 10 s the file names `0.0.2`; next `sbx list` → notice on stderr.
- S82. [installer] A session running (piped `sbx start`, held open) → `sbx update` exit 1, the refusal; `--version` still `0.0.1`.
- S83. [installer] No sessions → `sbx update` exit 0; within 30 s `sbx --version` = `0.0.2`.
- S84. [installer] After S83: `sbx start` (piped, `echo ok`) → output starts with `finishing sbx setup...`; session prints `ok`, exit 0.
- S85. [installer] A sandbox with an `@profile` junction to a host folder holding a file → `Update.exe uninstall --silent` → install root gone, `PATH` entry gone, Apps entry gone, `%LOCALAPPDATA%\sbxinst` gone, host file intact.

## Manual — on a VM

Checked by hand before announcing a release to colleagues; not automated.

- M1. Setup downloaded through a browser (Mark of the Web) → SmartScreen "Windows protected your PC"; More info → Run anyway installs.
- M2. Setup on Windows below build 26100 (Windows 10 or 11 23H2) → "not supported" message; nothing under `%LOCALAPPDATA%\sbx`.
- M3. Setup on a machine at build ≥ 26100 that fails the platform check (Windows Server 2025, or 24H2 below 26100.9278) → installs; `sbx start` refuses naming the requirement.
- M4. Non-silent Setup → opens the TUI in a new console; a new terminal finds `sbx`.
- M5. Uninstall from Settings → Apps → sbx → `%LOCALAPPDATA%\sbx` and `%LOCALAPPDATA%\sbx-data` gone, `PATH` entry gone.
- M6. S3 (MSBuild in a sandbox) with the default data folder `%LOCALAPPDATA%\sbx-data`.

## Changes to existing tests

Apply in `specs/tests.md` and `specs/tui/tests.md` when implementing:
- S1 — install via the hidden `sbx install` stays (dev zip); unchanged.
- S2 — `sbx start` before `sbx install` → runs the install step (prints `finishing sbx setup...`), session works; no longer an error.
- S15 — `sbx uninstall` output: the zip install names the install folder (C14); otherwise unchanged.
- S64 — TUI flow without Install and Uninstall: pending install step → main screen → … → Del removes it → Ctrl+C quits.
- E58 — drop "not installed" from the refusals (E95).
- T1–T3, T39, L1 — replaced as noted above.
