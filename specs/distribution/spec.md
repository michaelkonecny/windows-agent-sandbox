# Distribution — Spec

Status: approved
Last updated: 2026-12-08

## Goal

Users install sbx with one download and no admin rights, get `sbx` on `PATH`, and are told about new versions and update with one command.

## Approach

Velopack — Role: open-source installer and update framework for .NET apps ([docs](https://docs.velopack.io)); `vpk` (its CLI) packs a release, the `Velopack` NuGet package does the in-app update check and hooks.

- Holds: per-user `Setup.exe` (no elevation), self-updates from GitHub Releases — each update downloads the full package (~235 MB). Deltas: see Follow-ups.
- Notes: install root `%LOCALAPPDATA%\<packId>\`: the app in `current\` (replaced whole on every update), `Update.exe`, downloaded packages. Hooks — sbx run with `--veloapp-install|updated|obsolete|uninstall` — must exit within 30 s (install, uninstall) or 15 s (update), no UI.
- Versions: `vpk` and `Velopack` pinned to the same version at implementation time (1.2.161 on nuget.org, checked 2026-12-08).

Identifiers:
- `packId` = `sbx` — install root `%LOCALAPPDATA%\sbx\`. sbx's data folder is the sibling `%LOCALAPPDATA%\sbx-data\` (main spec, Data folder), never inside the install root: Velopack's uninstall deletes the root whole, and profiles hold junctions to host folders (`@profile` mounts) that a recursive delete might follow.
- `packTitle` = `sbx` — the name in Settings → Apps.
- Version: SemVer `MAJOR.MINOR.PATCH` (see Versions).
- Channel: GitHub Releases of `michaelkonecny/windows-agent-sandbox` (public; no token needed to read). Stable releases only; pre-releases are ignored by the update check.

## User-facing behaviour

### Install

1. Download `sbx-win-Setup.exe` from the repo's latest GitHub Release.
2. Run it. No admin prompt. SmartScreen may warn — More info → Run anyway.
3. Setup installs to `%LOCALAPPDATA%\sbx\`, then runs sbx's install hook:
   - Adds `<install root>\current` to the user `PATH` (not the machine `PATH`), once.
   - Runs the install step (as `sbx install`: Git bundle post-install, platform and shell checks). ~12 s measured on the dev machine (2026-12-08). Failure or timeout leaves sbx installed; the install step runs again on first use (see Install step on first use).
4. Setup opens the TUI in a new console window (Velopack starts the app after install).
5. `sbx` works in terminals opened after the install.

### Install step on first use

`sbx start` and the TUI run the install step themselves when it's pending — after a failed install hook, and after every update (`current\` is replaced, so the bundle's post-install step is pending again). `sbx start` prints `finishing sbx setup...` first; the TUI shows it as a progress line. An unsupported machine → `sbx start` refuses as today; the TUI shows the refusal in a dialog, then the main screen (list and remove still work).

### Update check

- Runs from `sbx start`, `sbx list`, `sbx status` and the TUI, on the host only — never in a container.
- At most once per 24 h per user; result kept in the data folder (`update-check.json`: last check time, latest version seen).
- Never delays a command: runs in the background; a timeout, no network or a GitHub error is silent (logged only).
- Announces from the cached result: a newer version than the running one → one line on stderr, `sbx <new> is available (you have <current>) - run 'sbx update'`. `sbx start` prints it before the session starts. TUI shows it in the footer.
- Off when `SBX_NO_UPDATE_CHECK=1` (system tests set it), and when sbx wasn't installed by Setup (dev builds, the zip).
- Source: GitHub Releases; `SBX_UPDATE_SOURCE` = a local folder of Velopack releases replaces it, for the update check and `sbx update` alike (see Testing).

### `sbx update`

Function: checks GitHub now and installs the newest stable release.

- Newest already running → `sbx <version> is up to date`, exit 0.
- Any session running → refuses: `error: <n> sessions running - end them first (sbx stop, or exit the shells)`, exit 1. Velopack replaces `current\` whole and would kill running sessions.
- Otherwise prints `updating sbx <current> -> <new>`, downloads the full package with progress, hands over to Velopack's updater (`WaitExitThenApplyUpdates`, silent, no restart), prints `sbx <new> is installed - run sbx again to use it`, exits 0. The swap completes within seconds of the exit.
- Not installed by Setup → `error: this sbx wasn't installed by sbx-win-Setup.exe - update it the way you installed it`, exit 1.
- Updates are applied only by `sbx update` — Velopack's apply-on-next-start is off.
- TUI: no Update action; the footer notice names `sbx update`.

### Uninstall

Windows Settings → Apps → sbx → Uninstall. sbx's uninstall hook:
- Removes every sandbox (as `sbx rm --all`) and the data folder.
- Removes `<install root>\current` from the user `PATH`.

Velopack then deletes the install root.

TUI: no Uninstall action; sbx settings shows `To uninstall sbx: Settings > Apps > sbx`.

### Hidden commands

`sbx install`, `sbx uninstall` — Role: dev and recovery tools, superseded for users by Setup and its hooks.

- Not in `--help`, the TUI or the user docs; still work as the main spec describes.
- Used by: dev builds and the test zip (no Setup, so no hooks); cleaning leftovers after a killed uninstall hook.
- `sbx uninstall` names the next step after its cleanup: `to remove sbx itself: Settings > Apps > sbx > Uninstall` (installed by Setup), or the install folder to delete (otherwise).
- Removal: see Follow-ups.

### Versions

Goal: release often without editing a version by hand.

- `MAJOR.MINOR`: set by hand in `Directory.Build.props`; bumped when it means something.
- `PATCH`: computed at release — the newest GitHub release with the same `MAJOR.MINOR`, plus 1; `0` when there is none. E.g. `v0.1.7` exists → `0.1.8`.
- Dev builds (`dotnet build`, `tools/package.py` alone): `MAJOR.MINOR.0-dev`.
- No version commits; the release tag `v<version>` marks the commit.
- `sbx --version` prints the running version.

### Release (maintainer)

`python tools/package.py` keeps building `artifacts/sbx-<version>/` and `artifacts/sbx-<version>.zip` — input for the system tests, not distributed.

```
python tools/release.py            # next version: build, pack into artifacts/releases/
python tools/release.py --publish  # ... and upload as GitHub Release v<version>
```

`tools/release.py` — Function: builds the next version and turns it into a Velopack release, optionally published.

- Phases: version (see Versions), build (`tools/package.py` with that version), pack (`vpk pack --noPortable --runtime win10.0.26100-x64 --delta none`, main exe `sbx.exe`), upload (`--publish` only: `vpk upload github --publish --tag v<version> --releaseName "sbx <version>" --targetCommitish <HEAD>`).
- Token: `GH_TOKEN`, else `gh auth token`.
- Refuse to publish when the working tree is dirty — the tag must name exactly what was built.
- Refuse to publish when `HEAD` isn't on `origin` — GitHub can't tag an unpushed commit.
- Needs: `vpk` from the repo's local dotnet tool manifest (`dotnet tool restore`); the Git bundle (`tools/build_bundle.py`).
- Test options (see Testing): `--pack-id <id>` (default `sbx`) — a release installing under another name; `--version <v>` — skip the version phase, take `<v>`; `--out <dir>` (default `artifacts/releases/`) — Velopack's output folder.
- Refuse `--publish` with a `--pack-id` other than `sbx` — test releases never reach GitHub.
- Prints progress per phase (build, pack and upload of ~220 MB take minutes).

## Edge cases

- Unsigned `sbx-win-Setup.exe` → SmartScreen "Windows protected your PC"; More info → Run anyway. README says so.
- Terminal open during install → `sbx` not found there; open a new terminal. Setup's final TUI window has the updated `PATH`.
- Setup run again on an installed machine → Velopack reinstalls/repairs; `PATH` entry not duplicated.
- Install root path → `current\` keeps its path across updates, so the install marker, the read-only grant of the install folder to containers and the `PATH` entry stay valid.
- A session started between `sbx update`'s session check and the swap → Velopack kills it (or asks). Accepted — narrow window.
- sbx run again within the seconds of the swap → may be killed by the updater or run the old version. Accepted.
- Velopack's hook handling (`VelopackApp.Build().Run()`) must not run in container init — container init stays dispatched first, before any other code.
- Uninstall hook exceeds 30 s (many or large profiles) → killed; the install root is still deleted; leftover data stays in `%LOCALAPPDATA%\sbx-data\`. Accepted; `sbx uninstall` from a re-install cleans it.
- Windows older than build 26100, or a non-x64 CPU → Setup refuses with Velopack's "not supported" message; nothing is installed. Velopack's check knows the build number only ([runtime docs](https://docs.velopack.io/packaging/runtime)).
- Any other unsupported machine (main spec, Platform requirements: Windows Server, a build not in the table, an update level below its minimum, MXC without ProcessContainer) → Setup installs; the install hook's install step refuses (logged); `sbx start` refuses naming the requirement; the TUI shows the refusal (see Install step on first use).
- `SBX_DATA` set → the update-check file lives there too.
- Existing zip installs (maintainer only) → run the old `sbx uninstall` first — it deletes the old data folder `%LOCALAPPDATA%\sbx\`, which is the new install root — delete the zip's folder, run Setup. No automatic migration.
- Data folder path 5 characters longer than before (`sbx-data` vs `sbx`) → profiles nest deeper; MSBuild's MAX_PATH limit (main spec, Sandbox profile; S3) must still hold — re-run S3.

## Testing

Goal: check every behaviour above without touching the maintainer's own sbx install.

- Unit (`Sbx.Engine.Tests`, `Sbx.Tests`, TUI headless tests): update check, `sbx update`, hooks, pending install step, hidden commands, `--version`, data-folder default — against fakes for Velopack, the user `PATH` and the release source.
- `tools/release.py` (Python `unittest`, stdlib, `tools/tests/`, no network): the publish refusals and the `vpk pack` command line. Not the version computation.
- Installer system tests (`Sbx.SystemTests`), real Setup and Velopack, on the dev machine:
  - Opt-in with their own `SBX_INSTALLER_TESTS=1` — they add a temporary Apps entry and user `PATH` entry.
  - Build two releases with `release.py --pack-id sbx-systest --version 0.0.1` / `0.0.2`, installed under `%LOCALAPPDATA%\sbx-systest\`; updates from that folder via `SBX_UPDATE_SOURCE`, offline.
  - Cover: silent install, repeat Setup, update notice, `sbx update` refused and applied, pending install step after update, uninstall — host files behind an `@profile` junction survive it.
  - Remove the test install in a finalizer, even after failures.
- Manual, on a VM: SmartScreen on a downloaded Setup; Setup's refusal below build 26100; an unsupported machine above it; non-silent Setup opening the TUI; uninstall from Settings → Apps; S3 with the `sbx-data` path.
- Not tested: publishing to GitHub and updating from it.

## Follow-ups

- Per-user MSI (`vpk pack --msi --instLocation PerUser`) — if IT wants to deploy via Intune/Group Policy; updates then work as with Setup.
- Code signing (company cert or Azure Artifact Signing) — removes the SmartScreen warning.
- Delta updates — only the files that changed since the previous release. Measured 2026-12-10 (local folder, 0.0.1 → 0.0.2): `sbx update` took 152 s, almost all of it Velopack rebuilding the ~240 MB package from the delta; the swap after exit took 1 s. The full package, same setup: 43 s. Revisit when the download, not the rebuild, is what users wait for: `release.py` downloads the previous release as the delta base and packs without `--delta none`; the client drops `MaximumDeltasBeforeFallback = -1`.
- TUI Update action.
- Remove `sbx install` and `sbx uninstall` (see Hidden commands) once a release has proven reliable.
- Release notes in the GitHub Release body.
- Run the Git bundle's post-install at build time, if its steps turn out machine-independent — then no install step on the user's machine at all.

## Non-goals

- Code signing — releases ship unsigned; SmartScreen warns once per download (see Edge cases).
- MSI — see Follow-ups.
- Automatic, unasked updates — sbx only announces; `sbx update` applies.
- Machine-wide install, other users on the machine — each user installs their own.
- Building the Git bundle in CI — releases are built on the maintainer's machine (MSYS2, runtime build).
- winget / Chocolatey / Microsoft Store listings.
- Per-machine install under Program Files.

