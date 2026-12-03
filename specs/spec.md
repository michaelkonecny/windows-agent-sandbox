# Windows Agent Sandbox — Spec

Status: draft
Last updated: 2026-12-03

Rewritten for MXC (2026-12-03): sandboxes are MXC ProcessContainers instead of per-sandbox Windows accounts. Decisions and their reasons: `specs/mxc/analysis.md`; evidence: `specs/mxc/experiment-feasibility/results.md`, `specs/mxc/spikes.md`. The per-account design is in git history.

## Goal

Give developers a self-service tool to run AI agents (starting with Claude Code) in isolated Windows environments with controlled filesystem access and network policies.

## Definitions

- MXC — Microsoft's SDK for policy-driven process containment (`Microsoft.Mxc.Sdk`). sbx uses its Windows backend, ProcessContainer.
- ProcessContainer — runs a process tree in an AppContainer with MXC's filesystem, network and UI policy. No elevation per launch.
- AppContainer — Windows' low-privilege app sandbox. Each container gets its own package SID; access needs an explicit grant.
- Sandbox — a (project folder, config file) pair. Created by its first `sbx start`, removed by `sbx rm`.
- Session — one `sbx start` and the container it runs. A sandbox has zero or more sessions.
- Sandbox profile — a folder sbx creates per sandbox and lays out like a Windows user profile; the sandbox's `USERPROFILE`, `HOME`, `APPDATA`, `LOCALAPPDATA`, `TEMP`. Holds tool settings, logins made inside, `git config --global`, package caches. Persists across sessions.
- History — sbx's record of sandboxes: folder, config path, profile, last start.
- Grant — a path the container may read (`ro`) or read and write (`rw`), set per session in the MXC request.
- Git bundle — the Git for Windows copy sbx ships, with a patched MSYS runtime (see Shell).
- Schannel — Windows' built-in TLS implementation (System32 `curl.exe`, PowerShell, .NET, WinHTTP/WinINet, Git's default backend).
- Revocation check — a TLS client asking the certificate authority whether a certificate was revoked, via CRL or OCSP URLs in the certificate; plain HTTP.
- SNI — Server Name Indication, the target domain in the TLS handshake. The proxy filters on it without decrypting.

## Architecture

### Engine

- Role: sandbox lifecycle — start, stop, remove — and everything under it: config parsing, history, sandbox profiles, MXC requests, proxy, credential relays, Git bundle.
- Interface: .NET library + CLI (`sbx`).
- Must not depend on: the TUI or any frontend.

### TUI

- Role: fullscreen terminal UI for interactive sandbox management.
- Holds: sandbox list (from history) with state, start/stop/remove, config editing.
- Depends on: engine (as a library).
- Must not depend on: MXC or Windows APIs directly — everything goes through the engine.

## Sandbox lifecycle

1. Install (one-time, unprivileged) — `sbx install` runs the Git bundle's post-install step and checks the platform (see Platform requirements) and the shells (see Shell).
2. Init — `sbx init` scaffolds `.sandbox/config.json` with defaults. The user edits it.
3. Start — `sbx start` in a project folder: on the first start of that (folder, config) pair, add a history entry and create its sandbox profile; then run the start checks (see Start checks) and launch a session — a container running the configured shell on the caller's console. The user runs agents and tools from that shell.
4. Stop — `sbx stop` ends every session of the sandbox.
5. Remove — `sbx rm` stops the sandbox's sessions, deletes its sandbox profile and history entry.
6. Uninstall — `sbx uninstall` removes every sandbox (as `sbx rm --all`) and sbx's data folder.

No step needs elevation (see Filesystem isolation for why none of the old install-time changes remain).

## Configuration

Project-local JSON file, `.sandbox/config.json` in the project folder, or any file passed as `--config`. Devcontainer-inspired.

```json
{
  "mounts": [
    { "source": ".", "mode": "rw" },
    { "source": "~/AppData/Local/Programs/Python/Python314", "mode": "ro" },
    { "source": "~/.ssh", "target": "@profile/.ssh", "mode": "ro" }
  ],
  "shell": "git-bash",
  "network": "claude-api-only",
  "forward": ["git-credentials", "ssh-agent"],
  "secrets": {
    "CLAUDE_CODE_OAUTH_TOKEN": { "file": "~/.sbx/claude-token" },
    "GH_TOKEN": { "env": "GH_TOKEN" }
  }
}
```

Paths: `.` is the project folder (the folder `sbx start` was given, also when `--config` points elsewhere); `~` is the host user's profile. Unknown keys are ignored.

### Mounts

- `source` — host file or folder. Granted at its real path; the sandbox sees the same path as the host.
- `mode` — `rw` or `ro`. Default `rw`.
- `target` — optional; only `@profile/<path>`. sbx makes the source appear at that path in the sandbox profile: a junction for a folder, a hardlink for a file. Use it for host logins and config that tools look for in the profile (e.g. `~\.ssh`). A folder source is also granted with `mode`; a hardlinked file needs no grant of its own.
  - Hardlinks only work on the same volume as the sandbox profile.
  - A tool that saves the file by writing a new one and renaming it over (atomic save) breaks the hardlink: the sandbox gets its own copy, the host file stays as it was. Claude Code saves its files this way — use `secrets` for its login (see Credentials).
- A `target` not starting with `@profile/` (configs from the per-account design) is ignored with a one-line warning; the mount is granted at its real path.
- Duplicate sources or targets are rejected at parse time.

### Shell

`"shell"`, default `git-bash`:
- `git-bash` — the Git bundle's `usr\bin\bash.exe`, as a login shell.
- `cmd` — `cmd.exe`.
- `powershell` — Windows PowerShell 5.1.
- `pwsh` — PowerShell 7+ (Store or Program Files install).

Git bundle: Git for Windows (PortableGit, checksum-verified) with `usr\bin\msys-2.0.dll` built from git-for-windows/msys2-runtime PR #148, plus `ptybridge.exe` (see Terminal). Stock Git for Windows can't run in an AppContainer: its runtime creates objects in global namespaces, grants only `Everyone` (which doesn't cover AppContainers), and its `fork()` breaks under forced ASLR (mxc#1061). Rebuild the bundle per Git for Windows release until #148 ships upstream.

`sbx install` reports missing shells as warnings. Start refuses to launch when the configured shell isn't found or isn't readable in the sandbox (e.g. pwsh installed per user without a `ro` mount).

### Network presets

`"network"`, default `none`:
- `none` — no TCP or UDP from the sandbox.
- `claude-api-only` — HTTPS to `api.anthropic.com`, related Anthropic domains and `platform.claude.com` (OAuth token exchange and refresh), plus plain-HTTP `GET` to the certificate authorities serving them, so revocation checks pass.
- `all` — unrestricted egress.

The domain lists live with the proxy. Custom allowlists come later (see Follow-ups).

### Forwarding and secrets

- `forward` — credential relays for this sandbox: `git-credentials`, `ssh-agent` (see Credentials).
- `secrets` — env vars set in the sandbox from a host-side source, read at every start: `{ "file": "<path>" }` (the file's content, trimmed) or `{ "env": "<NAME>" }` (from the `sbx start` process's environment). The config names the source, never the value. The source file is never granted to the sandbox.

## Filesystem isolation

A session's container can access:
- Its mounts, at their real paths, per `mode`.
- Its sandbox profile, read-write.
- `<project>\.sandbox\`, read-only, even inside a `rw` mount — the sandbox can't edit, replace or rename its own config.
- Read-only defaults: `C:\Windows`, `C:\Program Files`, `C:\Program Files (x86)` — close to what a standard user reads. Plus what Windows' own ACLs give every AppContainer (e.g. reading `C:\ProgramData`).
- The Git bundle, read-only (git-bash only).
- Listing: the names directly inside each folder on the path to a grant (`C:\`, `C:\Users`, `~`, …), but nothing below folders off that path. Needed so `cmd` runs programs by absolute path, Tab completion works, and MSBuild can resolve short paths (S2, S3).

Everything else is denied: reading the host user's profile (other than mounts), other projects, other sandboxes' folders and profiles, writing anywhere outside mounts and the profile — `C:\Windows`, `C:\Windows\Temp`, `C:\Program Files`, `C:\ProgramData`, `C:\Users\Public`, `C:\` included. Windows already denies AppContainers those writes, so sbx installs no ACL changes.

Sandbox A can't read or write sandbox B's files or profile, open B's processes, or signal them. Two sessions of one sandbox share files (mounts, profile), not processes — each container has its own package SID.

The sandbox profile is per sandbox: logins, caches, `TEMP` and `git config --global` aren't shared with other sandboxes or with the host.

## Network isolation

Fail-safe by design — both layers default to "no network":

1. MXC's per-container WFP egress (Windows Filtering Platform: kernel network filtering). `none`: everything denied. Proxied presets: the container can reach only its own proxy's loopback port — no other loopback port, no direct egress. `all`: egress allowed.
2. A proxy per session (`claude-api-only`) on its own loopback port, enforcing the preset's domain list: SNI for `CONNECT` tunnels, the request host for plain-HTTP `GET`. No TLS interception. Anything not on the list is refused.

If the proxy dies or a tool ignores the proxy settings, WFP blocks the traffic — no fallback to direct egress. Sandboxes with different presets run side by side; each session's proxy holds only that session's policy, so no per-connection lookup is needed.

Each proxied session gets MXC's per-container proxy setting (WinHTTP/WinINet, so Windows' own HTTP stack and Schannel revocation checks use it) and `HTTP_PROXY`/`HTTPS_PROXY` for tools with their own HTTP stack.

## Credentials

Three ways to give a sandbox a host login, chosen per sandbox in the config. Anything given is usable by the agent; the network preset still limits where.

- Secrets (`secrets`) — env vars from a host file or host env var. Claude Code: `CLAUDE_CODE_OAUTH_TOKEN`, a one-year token from `claude setup-token` (needs a Pro, Max, Ultra, Team or Enterprise plan). Also suits `GH_TOKEN`, `AZURE_DEVOPS_EXT_PAT`.
- Relays (`forward`) — the session's `sbx start` answers credential requests over named pipes only that session's container can open. The secret store stays on the host.
  - `git-credentials` — git in the sandbox asks through a credential helper sbx ships; `sbx start` runs `git credential fill` on the host (Git Credential Manager: GitHub, Azure DevOps). Only `get` is relayed; `store` and `erase` are ignored.
  - `ssh-agent` — `SSH_AUTH_SOCK` names a pipe that `sbx start` relays to the host's OpenSSH agent; the private key never enters the sandbox. Git uses Windows OpenSSH for this (Git Bash's own ssh can't use a pipe). Needs the host `ssh-agent` service running with keys added — one-time setup by the user, with admin.
  - Relays live as long as the session.
- Linked logins (mount `target: "@profile/..."`) — for logins tools only read, e.g. SSH key files.

Other CLIs (`gh`, `az`): log in inside the sandbox (kept in its profile) or use `secrets`.

Never granted: the host's `~\.claude` (hooks and settings there run outside the sandbox) or the host profile as a whole.

## User-facing behaviour

### CLI (engine)

```
sbx install                          # one-time setup (unprivileged)
sbx init [path]                      # scaffolds .sandbox/config.json in [path] (default: current dir)
sbx start [path] [--config file]     # opens a session; creates the sandbox on its first start
sbx stop [path] [--config file]      # ends every session of the sandbox
sbx status [path] [--config file]    # sandbox details; when running, per session: sbx start PID, container PID, proxy port
sbx list                             # history: every sandbox with its state
sbx rm [path] [--config file]        # removes the sandbox: stops it, deletes its profile and history entry
sbx rm --all                         # removes every sandbox, including orphaned profiles
sbx uninstall                        # sbx rm --all + sbx's data folder
```

Addressing: a sandbox is its project folder (`[path]`, default the current dir) plus its config file (`--config`, default `<path>\.sandbox\config.json`). The CLI never addresses sandboxes by name.

`sbx start` with non-console stdin (pipe or file) gives it to the shell and exits with the shell's exit code — scriptable and system-testable.

`sbx start` with no config file → one-line error pointing to `sbx init` (or `--config`); nothing is created. A path that doesn't exist → one-line error, non-zero exit. Never a .NET stack trace.

`sbx start` on a running sandbox prints `sandbox already running. starting another session..` and opens another session: same mounts, profile, preset. Sessions are independent: exiting one leaves the others running. Each session reads the config as it is at its own start.

`sbx list` shows, per sandbox: folder, config (when not the default), state (`running (<n> sessions)` / `stopped` / `folder missing`), last start. Profile folders with no history entry are listed as orphans.

`sbx rm` prints what it deletes — profile size, and that logins made inside the sandbox go with it. Works when the project folder no longer exists. Links in the profile (see Mounts) are removed without following them; their host files stay.

#### Start checks

Run on every `sbx start`, before launching; each failure is a one-line error, non-zero exit, no session:
- `sbx install` has run.
- The config parses.
- Every mount source exists (error names the mount).
- The shell is found and readable in the sandbox.
- Every secret's source exists (error names the env var and its source).
- Platform supported (see Platform requirements).

Then (re)create any missing profile link (see Mounts).

#### Terminal

`sbx start` with a console runs the shell on that console — the shell sees a console, not pipes. From the user's side it behaves like the shell run directly:
- Typed characters echo as typed; Backspace, arrow keys, command history and Tab completion work as the shell provides them.
- Colour and cursor escape sequences render in the host terminal; full-screen programs (editors, Claude Code's interactive UI) work.
- Ctrl+C goes to the sandboxed shell (interrupts the running command); `sbx start` and the session keep running.
- Resizing the host window resizes the sandbox's terminal.
- When the shell exits, `sbx start` restores the host console's modes and returns the shell's exit code.
- Closing the hosting console ends the session — its container and everything in it, background jobs included.

git-bash: Cygwin programs whose standard handles are a Windows console hang inside the container (S4). So `sbx start` switches the host console to raw VT mode and relays it over pipes to `ptybridge.exe` in the container, which runs bash on a Cygwin pseudo-terminal and applies resizes sent in-band.

### TUI

Fullscreen terminal application:
- Sandboxes from history, each shown by folder name, or by path when two share a name; state as in `sbx list`.
- Start, stop and remove.
- Details in `specs/tui/spec.md`.

## Edge cases

- Mount source doesn't exist → start refuses, naming the mount.
- Hardlink target on another volume than the sandbox profile → start refuses, naming the mount.
- Profile link removed or replaced (e.g. by an atomic save) → recreated at the next start; the sandbox's copy is discarded.
- Project folder moved or renamed → the next start creates a new sandbox (fresh profile); the old entry shows `folder missing` until `sbx rm`.
- Same folder, two config files → two sandboxes, two profiles.
- Two sandboxes mounting the same source → allowed; both get their grant.
- `sbx rm` / `sbx rm --all` on a running sandbox → stop its sessions first.
- `sbx rm --all` with a profile folder no history entry names (crash between creating it and writing the entry, lost history) → deleted too.
- A profile file is locked during `sbx rm` → report it, keep the history entry, exit non-zero; a retry finishes the job.
- Secret source empty or missing → start refuses, naming the env var.
- Host `ssh-agent` not running while `forward` has `ssh-agent` → the session starts; agent requests fail inside; `sbx start` prints a one-line warning.

---

## Technical design

How the engine builds each session. Module boundaries and contracts: `specs/architecture.md`.

### Container request

One MXC `ContainerRequest` per session, tier `BaseContainer` required (refuse anything else):
- UI enabled (`UiPolicy.Disable = false`). With UI disabled, console programs fail at start with 0xC0000142 (S1).
- Filesystem: grants per Filesystem isolation. Listing: `EnumeratePaths = [C:\]` plus `DeniedPaths` for every subfolder of each ancestor of a grant that isn't itself an ancestor or a grant — computed at each start. Skip junctions (denying `C:\Documents and Settings` denies `C:\Users`) and folders inside the default-readable trees (denying `C:\Program Files\WindowsPowerShell` breaks Windows PowerShell). Costs ~1.3 ms per deny at launch (spikes, Narrower list grant).
- Network per Network isolation. Proxied presets also need `Ingress.Default = Allow` and `Ingress.HostLoopback = Allow` (SDK requirement for an identity-less proxy) and no egress allow rules.
- Working directory: the project folder.
- No timeout.

### Environment

Built from scratch — nothing from the host environment crosses over except named `secrets`:
- Windows basics: `SystemRoot`, `windir`, `ComSpec`, `PATHEXT`, `OS`, `PROCESSOR_*`, `NUMBER_OF_PROCESSORS`.
- Profile: `USERPROFILE` and `HOME` (profile root), `APPDATA`, `LOCALAPPDATA`, `TEMP`, `TMP`, `DOTNET_CLI_HOME`, `NUGET_PACKAGES`, in the standard Windows layout. Inside an AppContainer, Windows derives known folders from `USERPROFILE`; a non-standard layout made MSBuild's FileTracker crash (S3).
- `PATH`: the host's `PATH` entries readable in the sandbox, then the shell's own folders.
- `PSModulePath`: the system module folders only (the host value names the host profile).
- Proxied presets: `HTTP_PROXY`, `HTTPS_PROXY`.
- Claude Code: `CLAUDE_CONFIG_DIR` (in the profile), `CLAUDE_CODE_GIT_BASH_PATH` (the bundle's `usr\bin\bash.exe`).
- git-bash: `CHERE_INVOKING=1` (start in the project folder).
- Relays: `SSH_AUTH_SOCK`; git's credential helper and `core.sshCommand` via `GIT_CONFIG_COUNT`/`GIT_CONFIG_KEY_*`/`GIT_CONFIG_VALUE_*`, so no gitconfig file changes.
- `secrets`.

### Session start sequence

1. Start checks (see Start checks).
2. Choose pipe names (relays) and the proxy port; start the proxy (proxied presets).
3. Spawn the container: the shell is preceded by a step that creates the AppContainer temp folder (`%LOCALAPPDATA%\Packages\<moniker>\AC\Temp`). Inside an AppContainer `GetTempPath` returns that folder whatever `TEMP` says, MXC doesn't create it, and the moniker is new on every launch, so only the container can (S3, S4).
4. Read the container's package SID from its process token; create the relay pipes with a DACL for that SID only (plus SYSTEM and the host user), and a low-integrity write label. Never `ALL APPLICATION PACKAGES` — every container on the machine could connect.
5. Attach: console inherited (`SpawnStdio.Inherit`) for cmd/powershell/pwsh; the VT relay to `ptybridge.exe` for git-bash.
6. Wait for the shell; tear down proxy and relays; return its exit code.

### Sandbox profile

- Under `%LOCALAPPDATA%\sbx\p\<id>\`, `<id>` short and random: the AppContainer temp folder nests ~150 characters below `LOCALAPPDATA`, and MSBuild fails past MAX_PATH (S3).
- Created at a sandbox's first start, with the standard profile folders.
- Deleting one never follows links.

### History

One JSON file under `%LOCALAPPDATA%\sbx`, outside every grant. Per sandbox: project folder, config path, profile id, last start. Running state comes from live sessions, not from the file.

### Git bundle

- Lives in sbx's install folder; granted read-only to git-bash sessions.
- Provenance recorded with the bundle: Git for Windows version and checksum, runtime source commit.
- Launched as `usr\bin\bash.exe --login` — Git's `bin\bash.exe` stub starts a bash that can't fork in the container (S4).
- Its `post-install.bat` runs once at `sbx install`, on the host.

### Assumptions validated

All in `specs/mxc/experiment-feasibility/results.md` (stages S0–S9: answer Yes, with the workarounds above) and `specs/mxc/spikes.md` (narrower listing, read-only config folder, system paths without ACL changes, profile links, relays, proxy per port).

### Tech stack

- C# / .NET 10, shipped as a self-contained single-file executable (+ MXC's native DLLs).
- `Microsoft.Mxc.Sdk` (1.1.0 at time of writing).
- TUI: Terminal.Gui v2.
- Proxy: in-process, per session.
- `ptybridge.exe`: C, built in MSYS2 against the patched runtime.
- System tests stay in Python (`tests/system`), black-box against the installed tool.

---

## Platform requirements

- Windows 11 24H2 build 26100.9278+, 25H2 26200.9278+ or 26H1 28000.2804+, with native PSEC (MXC 1.1.0's ProcessContainer). Not Windows Server.
- `sbx install` and `sbx start` refuse unsupported hosts with a one-line error naming the requirement.

## Follow-ups

- Detached sessions — an agent that outlives its terminal (needs a background host process owning the container and a reconnectable pseudo-console).
- Loopback inside the container under `claude-api-only` (local servers, `dotnet test`, Playwright) — blocked by MXC 1.1.0's proxied mode; revisit with a later MXC or a proxy-less preset pinned by IP.
- Custom network presets (user-defined domain allowlists).
- Secrets from Windows Credential Manager.
- Switch to stock Git for Windows once msys2-runtime #148 ships (keep `ptybridge.exe` unless the console hang is fixed too); report the Cygwin-on-console hang upstream.
- Build the Git bundle in CI; check redistribution licence obligations (Git, patched runtime) before distributing outside the team.
- NativeAOT build (MXC SDK and Terminal.Gui support unverified).
- Unverified items: `gh` login inside a container; Fortran (oneAPI) build; sleep/resume of a physical machine with sessions running.

## Known limitations

Accepted trade-offs, not bugs.

- Folder names one level inside each folder on the path to a grant are visible (e.g. every project folder next to the current one, top-level entries of the host profile). Contents aren't. Folders created after a session starts aren't hidden until the next start.
- Plain-HTTP requests to the allowed certificate authorities (`claude-api-only`) can carry data in their path — a low-bandwidth exfiltration route. Accepted so revocation checks work.
- Loopback between processes of one container fails under `claude-api-only` (see Follow-ups).
- Closing the hosting terminal ends the session.
- ICMP doesn't work in the sandbox (`ping` fails, whatever the preset).
- Hardlinked logins split from the host copy when a tool saves by atomic replace (see Mounts).
- MXC sends four required telemetry events per container that no setting turns off.

## Non-goals

- Cross-platform support — Windows only.
- Replacing or extending idea_sandbox — clean break.
- Running untrusted code from unknown sources — this isolates *agents*, not arbitrary adversarial payloads.
- Hardened security against a determined attacker escaping the sandbox — the threat model is preventing accidental damage and data leakage, not defeating a skilled adversary.
- GUI (non-terminal) frontend.
- VM-based isolation.
- Remote sandbox management — all local.

## Out of scope

- Authenticated package feeds beyond what `secrets` and the git relay give.
- GPU, DirectX, OpenGL in the sandbox.
- Attaching a debugger from outside the container.
- Surviving a reboot.
- Windows Server, ARM64, other Windows builds than Platform requirements.
