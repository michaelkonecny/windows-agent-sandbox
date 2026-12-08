# System tests

Black-box tests of what a user gets from the zip → `sbx install` → `sbx start`: every step drives the installed `sbx.exe` as a subprocess (or types it into a hosted console), with no fakes and no hand-made grants. Cases: `specs/tests.md`, System.

Meant for an MXC-capable machine. Your own sandboxes survive a run. The suite:

- runs sbx with its own data folder, `SBX_DATA` = `%LOCALAPPDATA%\sbxsys`, wiped at start; `%LOCALAPPDATA%\sbx` is left alone
- unzips the newest `artifacts/sbx-*.zip` (or `SBX_ZIP`) into a temp install folder and runs its `sbx install`
- creates fixture projects in temp and a host secret, `~\sbxsys-host-secret.txt`
- uninstalls sbx at the end, deletes the fixtures and the host secret
- copies sbx's session logs to `artifacts/system-test-logs/<time>` before uninstalling

## Run

1. `python tools/package.py` — builds the zip the suite installs.
2. From an unprivileged shell: `set SBX_SYSTEM_TESTS=1` (acknowledges the list above; without it every test skips), then `dotnet test --project tests/Sbx.SystemTests`.

Skips: the whole suite on an unsupported host (naming the requirement); `pwsh` cases when `sbx install` reports pwsh missing (e.g. only the Store build); IPv6 and host-route cases when the host itself has no such route.

## Layout

- `Harness/SystemSuite.cs` — opt-in gate, install from the zip, fixtures, uninstall at the end.
- `Harness/SbxCli.cs`, `SbxResult.cs`, `RunningSbx.cs` — run `sbx` (60 s limit per session), piped sessions, sessions left running; a failed expectation prints the transcript and the session's sbx log.
- `Harness/Shell.cs` — per-shell probe snippets. Each prints one line, `PROBE <id> OK|DENIED`; tests assert only on those lines.
- `Harness/ConPtySession.cs` — cmd hosted in a ConPTY the test types into; `ConsoleTest.cs` is the base of console tests.
- `Harness/HostProcesses.cs`, `HostListener.cs` — host-side process and token queries; listeners for reachability probes.
- `*Tests.cs` — one class per tests.md group (Lifecycle, StartCheck, ConfigSession, Filesystem, Network, DirectRoute, ProxyRoute, Process, Console, TypedIsolation).
