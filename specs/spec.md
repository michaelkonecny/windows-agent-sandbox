# Windows Agent Sandbox — Spec

Status: approved
Last updated: 2026-12-20

## Goal

Give developers a self-service tool to run AI agents (starting with Claude Code) in isolated Windows environments with controlled filesystem access and network policies.

## Architecture

### Engine

- Role: sandbox lifecycle — start, stop, remove — and everything under it: config parsing, history, sandbox profiles, MXC requests, proxy, session environment, Git bundle.
- Runs on: MXC (Microsoft Execution Containers, `Microsoft.Mxc.Sdk`), ProcessContainer backend — each session is an AppContainer (Windows' low-privilege app sandbox) with its own package SID.
- Interface: .NET library + CLI (`sbx`).
- Must not depend on: the TUI or any frontend.

### TUI

- Role: fullscreen terminal UI for interactive sandbox management.
- Holds: every CLI action except the hidden ones (sandbox list with state, start, stop, remove) plus config and user settings editing.
- Depends on: engine (as a library).
- Must not depend on: MXC or Windows APIs directly — everything goes through the engine.

## Sandbox lifecycle

A sandbox is a project folder plus its config file. Each `sbx start` opens a session — a container running the configured shell. Every sandbox has a sandbox profile: a folder sbx creates, laid out like a Windows user profile and used as the sandbox's `USERPROFILE`, `HOME`, `APPDATA`, `LOCALAPPDATA` and `TEMP`. It holds tool settings, logins made inside the sandbox, `git config --global` and package caches, persists across sessions, and isn't shared with other sandboxes or the host.

1. Install (one-time, unprivileged) — `sbx-win-Setup.exe`; its install hook runs the install step: the Git bundle's post-install step (see Shell), platform check (see Platform requirements), shell check. `sbx start` and the TUI run the step when it's pending ([distribution](distribution/spec.md), Install step on first use).
2. Init — `sbx init` scaffolds `.sbx/config.json`: the project folder mounted `rw`, shell `git-bash`, network `none`. The user edits it.
3. Start — `sbx start` in a project folder: on a sandbox's first start, add it to sbx's history (folder, config path, profile, last start) and create its sandbox profile; then run the start checks (see Start checks) and launch a session on the caller's console. The user runs agents and tools from that shell.
4. Stop — `sbx stop` ends every session of the sandbox.
5. Remove — `sbx rm` stops the sandbox's sessions, deletes its sandbox profile and history entry.
6. Uninstall — Settings → Apps → sbx; the uninstall hook removes every sandbox (as `sbx rm --all`) and sbx's data folder ([distribution](distribution/spec.md), Uninstall).

sbx ships as a per-user `Setup.exe` that updates itself from GitHub Releases: see [distribution](distribution/spec.md).

No step needs elevation.

### Sandbox name

What the TUI, a session's shell prompt and Claude Code's status line call a sandbox. Never used to address one (see CLI). Derived from the history each time it's shown, not stored:
- Use the project folder's name.
- Use the folder's full path instead when another sandbox's folder has the same name (case ignored).
- Append the config file's name when several sandboxes share the folder: `app (ci.json)`, or `C:\code\app (ci.json)` when another folder is also named `app`.

A session keeps the name it started with; adding or removing other sandboxes changes it from the next start.

## Configuration

Project-local JSON file, `.sbx/config.json` in the project folder, or any file passed as `--config`. Devcontainer-inspired.

```json
{
  "mounts": [
    { "source": ".", "mode": "rw" },
    { "source": "~/AppData/Local/Programs/Python/Python314", "mode": "ro" },
    { "source": "~/.ssh", "target": "@profile/.ssh", "mode": "ro" }
  ],
  "shell": "git-bash",
  "network": "claude-api-only",
  "environment": {
    "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
    "CLAUDE_CODE_OAUTH_TOKEN": { "file": "~/.sbx/claude-token" },
    "GH_TOKEN": { "env": "GH_TOKEN" }
  },
  "command": "claude"
}
```

Paths: `.` is the project folder (the folder `sbx start` was given, also when `--config` points elsewhere); `~` is the host user's profile. Unknown keys are ignored.

Sandbox aliases, for mount targets and `environment` values:
- `@profile/<path>` — in the sandbox profile, shared by every session of the sandbox and kept across sessions.
- `@session/<path>` — in the session folder: a folder in the sandbox profile that belongs to one session and is deleted when that session ends (see Session folder). Use it for state sessions must not share, e.g. `"CLAUDE_CONFIG_DIR": "@session/claude"`.

### Mounts

- `source` — host file or folder. Granted at its real path; the sandbox sees the same path as the host.
- `mode` — `rw` or `ro`. Default `ro`.
- `target` — optional; only `@profile/<path>` or `@session/<path>`. sbx makes the source appear at that path: a junction for a folder, a hardlink for a file. Use `@profile/` for host logins and config that tools look for in the profile (e.g. `~\.ssh`); `@session/` for host files a session-only folder needs (e.g. `settings.json` under `@session/claude`). A folder source is also granted with `mode`; a hardlinked file needs no grant of its own.
  - `@session/` links are made at each session start, in that session's folder, and go with it — the session end removes the link, never the host file or folder.
  - Hardlinks only work on the same volume as the sandbox profile.
  - A tool that saves the file by writing a new one and renaming it over (atomic save) breaks the hardlink: the sandbox gets its own copy, the host file stays as it was. Claude Code saves its files this way — give its login through `environment` (see Credentials).
- A `target` not starting with `@profile/` or `@session/` is ignored with a one-line warning; the mount is granted at its real path.
- Duplicate sources or targets, and targets containing `..`, are rejected at parse time.

### Shell

`"shell"`, default `git-bash`:
| value | full name (shown by the TUI) | runs |
| --- | --- | --- |
| `git-bash` | Git Bash | the Git bundle's `usr\bin\bash.exe`, as a login shell |
| `cmd` | Command Prompt | `cmd.exe` |
| `powershell` | PowerShell 5.1 | `powershell.exe` |
| `pwsh` | PowerShell 7+ | `pwsh.exe` (Program Files install, or a per-user install with a `ro` mount) |

Git bundle: the copy of Git for Windows sbx ships in its install folder, plus `ptybridge.exe` (see Terminal) — a Git for Windows installed on the host can't run in a container. What it's built from and why: [architecture](architecture.md), Git bundle.

Every shell gets the bundle's `git` first on `PATH`, ahead of any host Git (see Session environment).

The install step (see Sandbox lifecycle) reports missing shells as warnings. Start refuses to launch when the configured shell isn't found or isn't readable in the sandbox (e.g. pwsh installed per user without a `ro` mount).

pwsh from the Microsoft Store can't run in a sandbox: its files grant execute only to its own package's capabilities, not to AppContainers, so no process in a container may start it. sbx doesn't use it — with only the Store install present, pwsh counts as not found and the message names the MSI install.

### Network presets

`"network"`, default `none`:
- `none` — no TCP or UDP from the sandbox, over IPv4 or IPv6.
- `claude-api-only` — HTTPS to `api.anthropic.com`, related Anthropic domains and `platform.claude.com` (OAuth token exchange and refresh), plus plain-HTTP `GET` to the certificate authorities serving them, so revocation checks pass.
- `all` — unrestricted egress.

The domain lists live with the proxy. Custom allowlists come later (see Follow-ups).

### Environment variables

`"environment"` — env vars set in the sandbox, read at every start. Each value is either a string, set as is, or a host-side source: `{ "file": "<path>" }` (the file's content, trimmed) or `{ "env": "<NAME>" }` (from the `sbx start` process's environment). A source file is never granted to the sandbox.

Give tokens through a source, never as a string — the config file is readable inside the sandbox and often committed.

A string value that is an alias becomes the full Windows path it names in the sandbox:
- Expand `@profile`, `@session`, and values starting with `@profile/` or `@session/` — e.g. `@session/claude` → `<profile>\s\<session id>\claude`. `/` becomes `\`.
- Expand only a whole value that starts with an alias: `x@session/a`, `@sessionx` stay as written.
- Reject `..` or `;` in an alias value, naming the variable (config error) — `;` lists aren't split, so `@session/a;@session/b` would give a broken path.
- Create nothing beyond the session folder: the tool creates its own folder under it.
- A literal value starting with `@profile/` or `@session/` can't be set.

### Launch command

`"command"` — a command each session runs in its shell right after the shell starts, e.g. `claude`. Default: none.

- Write it in the configured shell's language; it runs as if typed at the first prompt — after the shell's startup files, with the session's environment, aliases and functions.
- When it exits, the session stays at the shell's prompt. Its exit code is ignored; Ctrl+C stops it like any typed command.
- Runs only when `sbx start` has a console (TUI sessions included). With non-console stdin it doesn't run — the piped input stays the shell's.
- Runs once per session: shells started inside the session don't run it again.
- The user setting `command` replaces it when non-empty (see User settings).

Rules:
- `command` not a string → config error.
- Empty or whitespace only → no command.

### Workarounds (experimental)

`"workarounds"` — a list of named workarounds for platform gaps, default empty. Each is temporary: drop it once the platform fixes its gap. Evidence: [experiment-pipe-hook](workarounds/evidence/vs-cpp-build/experiment-pipe-hook/experiment.md) and each workaround's spec. User docs: `docs/configuration.md`, `workarounds` — one line per workaround on what it's for, marked experimental.

Rules:
- An unknown name → config error.
- `workarounds` not a list of strings → config error.

- [`wait-named-pipe`](workarounds/wait-named-pipe/spec.md) - .NET Framework pipe waits find the container's pipes; owner-only .NET pipes (MSBuild's nodes, `PipeOptions.CurrentUserOnly`) admit the container — Roslyn's `MSBuildWorkspace` loads solutions.
- [`find-named-pipe`](workarounds/find-named-pipe/spec.md) - a search of the pipe file system for one pipe finds the container's own; devenv's ServiceHub starts.
- [`vs-common-registry`](workarounds/vs-common-registry/spec.md) - a denied `HKCU\Software\Microsoft\VSCommon` reads as absent; devenv's sign-in packages load.
- [`vs-unicode-output`](workarounds/vs-unicode-output/spec.md) - children don't get `VS_UNICODE_OUTPUT`; `link.exe` restarted for a full link doesn't crash in Visual Studio builds.
- [`intel-z7`](workarounds/intel-z7/spec.md) - Intel compilers put debug info in each object (`/Z7`) instead of the unreachable PDB server; MSBuild stops recompiling them every build.
- [`claude-voice`](workarounds/claude-voice/spec.md) - Claude Code's audio module doesn't crash `claude.exe` when `/voice` starts recording; voice dictation works.

The hook workarounds (all but `intel-z7`) are implemented in a common DLL: see [workaround-hooks DLL](workarounds/workaround-hooks-dll-spec.md).

## User settings

Role: per-user settings for every sandbox on this machine.

- File: `settings.json` in sbx's data folder (see Data folder). Missing → no settings. Only the user (by hand) or the TUI (see [TUI spec](tui/spec.md), sbx settings) writes it.
- Keys:
  - `command` — launch command for every session. Non-empty → replaces the config's `command` (see Launch command); unset, empty or whitespace only → the config's applies. Can't switch a config's command off.
- Unknown keys ignored.
- Read at every start (see Start checks).
- Never visible in a sandbox: the data folder is in no grant.
- Uninstall deletes it with the data folder.

## Filesystem isolation

A grant is a path the container may read (`ro`) or read and write (`rw`). A session's container can access:
- Its mounts, at their real paths, per `mode`.
- Its sandbox profile, read-write.
- `<project>\.sbx\`, read-only, even inside a `rw` mount — the sandbox can't edit, replace or rename its own config.
- Read-only defaults: `C:\Windows`, `C:\Program Files`, `C:\Program Files (x86)` — the trees Windows' own ACLs open to every AppContainer (full list of what Windows opens: [appcontainer-default-access.md](mxc/appcontainer-default-access.md)).
- sbx's install folder (sbx itself, the Git bundle), read-only — each session's first step runs sbx inside the container (see Session start sequence).
- Listing: the names directly inside each folder on the path to a grant (`C:\`, `C:\Users`, `~`, …), but nothing below folders off that path. Needed so `cmd` runs programs by absolute path, Tab completion works, and MSBuild can resolve short paths (S2, S3).

Everything else is denied: reading the host user's profile (other than mounts), other projects, other sandboxes' folders and profiles, writing anywhere outside mounts and the profile — `C:\Windows`, `C:\Windows\Temp`, `C:\Program Files`, `C:\ProgramData`, `C:\Users\Public`, `C:\` included. sbx changes no ACLs.

Sandbox A can't read or write sandbox B's files or profile, open B's processes, or signal them. Two sessions of one sandbox share files (mounts, profile), not processes — each container has its own package SID.

## Network isolation

Fail-safe by design — both layers default to "no network":

1. MXC's per-container WFP egress (Windows Filtering Platform: kernel network filtering), IPv4 and IPv6. `none`: everything denied. Proxied presets: the container can reach only its own proxy's loopback port — no other loopback port, none of the host's own addresses, no direct egress. `all`: egress allowed.
2. A proxy per session (`claude-api-only`) on its own loopback port, enforcing the preset's domain list. No TLS interception. Anything not allowed below is refused:
   - `CONNECT` only to port 443 of a listed domain, by name — never an IP literal.
   - Before connecting upstream, the proxy reads the TLS ClientHello; its SNI (the target domain in the TLS handshake) must equal the `CONNECT` host. No ClientHello, or no SNI → refused.
   - Plain HTTP: only `GET` in absolute form, to port 80 of a listed certificate-authority host; a `Host` header naming another host → refused. Forwarded to the URI's host only.
   - Upstream address: the proxy connects only to public addresses — a listed name resolving to a loopback, private, link-local or unspecified address (IPv4 or IPv6) → refused.

If the proxy dies or a tool ignores the proxy settings, WFP blocks the traffic — no fallback to direct egress. Windows services that fetch on a caller's behalf (BITS, the WebDAV redirector) don't fetch for a sandbox under `none` or `claude-api-only`. Sandboxes with different presets run side by side; each session's proxy holds only that session's policy.

Each proxied session gets MXC's per-container proxy setting (WinHTTP, used by Windows' own HTTP stack and certificate revocation checks) and `HTTP_PROXY`/`HTTPS_PROXY` for tools with their own HTTP stack. WinINet-based clients that read neither — Windows PowerShell 5.1's `Invoke-WebRequest` — go direct and are blocked (see Known limitations).

## Credentials

Two ways to give a sandbox a host login, chosen per sandbox in the config. Anything given is usable by the agent; the network preset still limits where.

- Environment sources (`environment` with `file` or `env`) — env vars from a host file or host env var. Claude Code: `CLAUDE_CODE_OAUTH_TOKEN`, a one-year token from `claude setup-token` (needs a Pro, Max, Ultra, Team or Enterprise plan). Also suits `GH_TOKEN`, `AZURE_DEVOPS_EXT_PAT`.
- Linked logins (mount `target: "@profile/..."`) — for logins tools only read, e.g. SSH key files.

Otherwise log in inside the sandbox; the login is kept in its profile.

Never granted: the host's `~\.claude` (hooks and settings there run outside the sandbox) or the host profile as a whole.

## User-facing behaviour

### CLI (engine)

```
sbx init [path]                      # scaffolds .sbx/config.json in [path] (default: current dir)
sbx start [path] [--config file]     # opens a session; creates the sandbox on its first start
sbx stop [path] [--config file]      # ends every session of the sandbox
sbx status [path] [--config file]    # sandbox details; when running, per session: sbx start PID, container PID, proxy port
sbx list                             # history: every sandbox with its state
sbx rm [path] [--config file]        # removes the sandbox: stops it, deletes its profile and history entry
sbx rm --all                         # removes every sandbox, including orphaned profiles
sbx update                           # installs the newest release (see distribution)
```

Hidden — not in `--help` or the docs, for dev builds and the test zip ([distribution](distribution/spec.md), Hidden commands): `sbx install` (the install step), `sbx uninstall` (`sbx rm --all` + sbx's data folder).

Addressing: a sandbox is its project folder (`[path]`, default the current dir) plus its config file (`--config`, default `<path>\.sbx\config.json`). The CLI never addresses sandboxes by name.

`sbx start` with non-console stdin (pipe or file) gives it to the shell and exits with the shell's exit code — scriptable and system-testable.

`sbx start` with no config file → one-line error pointing to `sbx init` (or `--config`); nothing is created. A path that doesn't exist → one-line error, non-zero exit. Never a .NET stack trace.

`sbx start` on a running sandbox prints `sandbox already running. starting another session..` and opens another session: same mounts, profile, preset. Sessions are independent: exiting one leaves the others running. Each session reads the config as it is at its own start.

`sbx list` shows, per sandbox: folder, config (when not the default), state (`running (<n> sessions)` / `stopped` / `folder missing`), last start. Profile folders with no history entry are listed as orphans.

`sbx rm` prints what it deletes — profile size, and that logins made inside the sandbox go with it. Works when the project folder no longer exists. Links in the profile (see Mounts) are removed without following them; their host files stay.

#### Start checks

Run on every `sbx start`, before launching; each failure is a one-line error, non-zero exit, no session:
- The install step has run — `sbx start` runs it itself when pending (see [distribution](distribution/spec.md), Install step on first use).
- The config parses.
- The user settings file parses, when present (error: `settings file <path>: <reason>`).
- Every mount source exists (error names the mount).
- The shell is found and readable in the sandbox.
- Every `environment` source exists (error names the env var and its source).
- Platform supported (see Platform requirements).

Then (re)create any missing profile link (see Mounts).

#### Terminal

`sbx start` with a console runs the shell on that console — the shell sees a console, not pipes. From the user's side it behaves like the shell run directly:
- Typed characters echo as typed; Backspace, arrow keys, command history and Tab completion work as the shell provides them.
- Colour and cursor escape sequences render in the host terminal; full-screen programs (editors, Claude Code's interactive UI) work.
- Ctrl+C goes to the sandboxed shell (interrupts the running command); `sbx start` and the session keep running.
- Resizing the host window resizes the sandbox's terminal.
- When the sandboxed shell exits, the host console's modes are restored and the sandboxed shell's exit code is returned.
- Closing the hosting console ends the session — its container and everything in it, background jobs included.

git-bash: `sbx start` switches the host console to raw VT mode and relays it over pipes to `ptybridge.exe` in the container, which runs bash on a Cygwin pseudo-terminal and applies resizes sent in-band — Cygwin programs on a Windows console hang inside the container (S4). The host console passes line feeds through as they are (`DISABLE_NEWLINE_AUTO_RETURN`): a bare line feed moves down one row in the same column, as on any VT terminal — the pseudo-terminal already adds the carriage return where bash asks for one, and full-screen programs (Claude Code among them) move down with bare line feeds. Native console programs started from bash get a console from Cygwin's pseudo console (needs the bundle's runtime patch, see [architecture](architecture.md), Git bundle).

### TUI

Fullscreen terminal application that mirrors the CLI: every command has a TUI action, with the CLI's wording for states, notices and errors. Adds config and user settings editing. Details in `specs/tui/spec.md`.

## Edge cases

- Mount source doesn't exist → start refuses, naming the mount.
- Hardlink target on another volume than the sandbox profile → start refuses, naming the mount.
- Profile link removed or replaced (e.g. by an atomic save) → recreated at the next start; the sandbox's copy is discarded.
- Project folder moved or renamed → the next start creates a new sandbox (fresh profile); the old entry shows `folder missing` until `sbx rm`.
- Same folder, two config files → two sandboxes, two profiles.
- Two sandboxes mounting the same source → allowed; both get their grant.
- `sbx rm` / `sbx rm --all` on a running sandbox → stop its sessions first.
- `sbx rm --all` with a profile folder no history entry names (crash between creating the folder and writing its entry) → deleted too.
- A profile file is locked during `sbx rm` → report it, keep the history entry, exit non-zero; a retry finishes the job.
- `environment` source empty or missing → start refuses, naming the env var.

## Documentation

Goal: tell users how to install, configure and use sbx, matching the current behaviour.

- Audience: users of sbx — developers running agents in sandboxes. Not contributors.
- Lives in: the repo only — `README.md` (pitch, requirements, install, quickstart, links) and `docs/`:
  - `configuration.md` — config file: mounts, shell, network, environment, launch command; user settings.
  - `credentials.md` — giving a sandbox a host login.
  - `cli.md` — one card per command.
  - `tui.md` — the fullscreen UI.
  - `security.md` — what a sandbox can and can't reach; known limitations.
- Kept in sync by: the `/docs-update` skill (`.claude/skills/docs-update/`) — diffs against the last docs commit and updates only the affected pages. The repo's `CLAUDE.md` says to run it after every user-visible change.
- This spec stays the source of truth; the docs are task-oriented and may omit technical detail, never contradict it.

---

## Technical design

How the engine builds each session. Module boundaries and contracts: `specs/architecture.md`.

### Container request

One MXC `ContainerRequest` per session, tier `BaseContainer` required (refuse anything else):
- UI enabled (`UiPolicy.Disable = false`) — else console programs fail with 0xC0000142 (S1).
- Filesystem: grants per Filesystem isolation. Listing: `EnumeratePaths = [C:\]` plus `DeniedPaths` for every subfolder of each ancestor of a grant that isn't itself an ancestor or a grant — computed at each start. Skip ancestors inside another grant (the project folder holds the `.sbx\` grant; denying its other subfolders would cut the project mount). Skip junctions (denying `C:\Documents and Settings` denies `C:\Users`), folders inside the read-only default trees (denying `C:\Program Files\WindowsPowerShell` breaks Windows PowerShell), and `C:\ProgramData` (left listable in every tested run). Costs ~1.3 ms per deny at launch (spikes, Narrower list grant).
- Network per Network isolation. Proxied presets also need `Ingress.Default = Allow` and `Ingress.HostLoopback = Allow` (SDK requirement for an identity-less proxy) and no egress allow rules.
- Working directory: the project folder.
- No timeout.

### Session environment

Start from a fresh logon environment — the host user's system and user variables as Windows builds them for a new logon (`CreateEnvironmentBlock`), not the `sbx start` process's environment, so variables set only in the launching terminal don't cross over. Then set:
- Profile: `USERPROFILE` and `HOME` (profile root), `APPDATA`, `LOCALAPPDATA`, `TEMP`, `TMP`, `DOTNET_CLI_HOME`, `NUGET_PACKAGES`, in the standard Windows layout — MSBuild's FileTracker crashes on any other (S3).
- `PATH`: the Git bundle's `git\cmd` first, in every shell — the bundle's git works in a container, a host Git for Windows doesn't (see Shell); then the host entries readable in the sandbox; then the shell's own folders. git-bash: the install folder's `shims` ahead of all (see Claude Code status line).
- `PSModulePath`: the system module folders only (the host value names the host profile).
- Proxied presets: `HTTP_PROXY`, `HTTPS_PROXY`.
- Claude Code: `CLAUDE_CONFIG_DIR` (in the profile), `CLAUDE_CODE_GIT_BASH_PATH` (the bundle's `usr\bin\bash.exe`), `SBX_CLAUDE_SETTINGS` (see Claude Code status line), `SBX_CLAUDE_LAUNCHER` (workaround `claude-voice`, below).
- git-bash: `CHERE_INVOKING=1` (start in the project folder).
- `SBX_SANDBOX`: the sandbox name (see Sandbox name) — for scripts and custom prompts (starship, oh-my-posh).
- Prompt variables (see Shell prompt).
- Hook workarounds on (all but `intel-z7`; see Workarounds): `SBX_WORKAROUND_HOOKS` = the hook workarounds that are on, comma-separated, in the order listed under Workarounds. None on: unset by sbx.
- Profiler-loaded hook workarounds on (`wait-named-pipe`, `find-named-pipe`, `vs-common-registry`, `vs-unicode-output`): `COR_ENABLE_PROFILING=1`, `COR_PROFILER={2D2CAFA2-B237-4218-85EB-8743A6EC34AE}` (the workaround-hooks DLL's CLSID), `COR_PROFILER_PATH_64` and `COR_PROFILER_PATH_32` = the install folder's `workaround-hooks\x64\workaround-hooks.dll` and `workaround-hooks\x86\workaround-hooks.dll`. None of them on: sbx sets none of these.
- Workaround `wait-named-pipe` on: also `CORECLR_ENABLE_PROFILING=1`, `CORECLR_PROFILER` = the same CLSID, `CORECLR_PROFILER_PATH_64` and `CORECLR_PROFILER_PATH_32` = the same two DLLs — modern .NET (5 and later) reads these, not `COR_*`. Off: sbx sets none of these.
- Workaround `claude-voice` on: `SBX_CLAUDE_LAUNCHER` = the install folder's `workaround-hooks\x64\with-hooks.exe` (see Claude Code status line). Off: removed.
- The config's `environment`.
- Workaround `intel-z7` (see Workarounds): `__INTEL_POST_FFLAGS` and `__INTEL_POST_CFLAGS` = `/Z7`, or the config's value + ` /Z7`; `ForceImportAfterCppTargets` = the install folder's `msbuild\sbx-intel-z7.targets`.
- `SBX_COMMAND`: the launch command, or removed (see Launch command technical design).

#### Shell prompt

Every shell's prompt starts with `(sbx:<sandbox name>) `, like a Python venv's `(venv) `:
- cmd: `PROMPT` = the tag (`$` escaped as `$$`) + the logon environment's `PROMPT`, or `$P$G` when it has none.
- git-bash: `PROMPT_COMMAND` puts the tag in front of `PS1` before each prompt, unless `PS1` already starts with it. The tag reads `$SBX_SANDBOX`, so the name is never parsed as prompt escapes. Needed because Git for Windows' `/etc/profile.d/git-prompt.sh` overwrites any inherited `PS1`. A `PROMPT_COMMAND` set in the user's bash startup files replaces sbx's — no tag then.
- powershell, pwsh: started with `-NoExit -EncodedCommand <script>`; after the profiles load, the script wraps the current `prompt` function. A `prompt` function defined later replaces the wrapper.

#### Launch command technical design

Effective command: the user setting's `command` when non-empty, else the config's (see Launch command, User settings).

- git-bash, powershell, pwsh: read it from `SBX_COMMAND`, never from their command line — bash parses its command line by Cygwin's own argv rules. cmd: gets it on its command line (below).
- Set `SBX_COMMAND` only when the session has a console and a command applies. Otherwise remove it — also when the logon environment or the config's `environment` sets it, so a piped session never runs one.
- Set it after the config's `environment` — the config's `environment` can't override it.
- Have each shell remove `SBX_COMMAND` from its own environment before running the command, so shells started inside the session don't run it again:
  - git-bash: `PROMPT_COMMAND` (see Shell prompt), after tagging `PS1`: when `SBX_COMMAND` is set, copy it, unset it, `eval` the copy. Runs once, before the first prompt, after every startup file. A `PROMPT_COMMAND` set in the user's bash startup files replaces sbx's — no launch command then (see Known limitations).
  - powershell, pwsh: the startup script (see Shell prompt), after defining `claude`: when `$env:SBX_COMMAND` is set, remove it and run the copy with `Invoke-Expression`.
  - cmd: `/K` gets `set "SBX_COMMAND=" & <command>`, the command verbatim — cmd parses the rest of its command line as a typed line, so `%VAR%`s expand and `&` splits commands as typed. Passing `%SBX_COMMAND%` instead would expand only once: a `%VAR%` inside the command would stay as written. After the `claude` macro when there is one: `/K doskey claude=… $* & set "SBX_COMMAND=" & <command>`. Without a command: `/K` as before.
- Name the command's source (`settings` or `config`) in the session log, never its text — it may hold a secret.

#### Claude Code status line

Claude Code's status line ends with `[sbx:<sandbox name>]`, also when the profile's Claude config folder is a link to a host folder (see Mounts). Claude Code runs `statusLine.command` through Git Bash (here the bundle's, via `CLAUDE_CODE_GIT_BASH_PATH`) and shows what it prints. sbx never writes Claude Code's `settings.json`: each shell's `claude` passes `--settings <file>` instead. Settings given that way outrank user and project settings ([Claude Code docs, settings precedence](https://code.claude.com/docs/en/settings.md); checked with Claude Code 2.1.339 on 2026-12-08).

Settings file: at each session start, before the container spawns, sbx writes `AppData\Local\sbx\claude-settings.json` in the profile, holding only `statusLine`. The name is read from `SBX_SANDBOX` when the command runs, never pasted into it. The user's status line comes from `settings.json` in the session's `CLAUDE_CONFIG_DIR` — the config's `environment` value, alias expanded, when it sets one, else the profile's — read through links after the session's links are made, never written:
- No file, or no `statusLine` → `{ "type": "command", "command": "printf '[sbx:%s]' \"$SBX_SANDBOX\"" }`.
- A string `statusLine.command` → that `statusLine`, its other keys (`padding`, …) kept, with `command` = `printf '%s [sbx:%s]' "$(⏎<that command>⏎)" "$SBX_SANDBOX"` (⏎: a line break). The tag ends the user's last line: `$( )` drops trailing line breaks, which would otherwise put the tag on a row of its own; the line breaks around the command keep a trailing `#` comment in it from swallowing the `)`.
- `statusLine.command` starts with `printf '(sbx:%s) ' "$SBX_SANDBOX"` (an sbx before this format wrote it there) → drop that and a following `;` first; nothing left → as no `statusLine`.
- Doesn't parse, or `statusLine` has no string `command` → as no `statusLine`, with a warning in the session log.
- Write a temp file, then rename over. Skip the write, with a warning in the session log, when the file or a folder on its way from the profile root is a link — it may be a host file (see Mounts) — or the write fails. Never refuse a session over it.
- `SBX_CLAUDE_SETTINGS` = the file's path; set only when the file was written.

`claude` in each shell puts `--settings "$SBX_CLAUDE_SETTINGS"` in front of the user's arguments when the variable is set, and starts the real `claude` through `"$SBX_CLAUDE_LAUNCHER"` when that is set (workaround `claude-voice`, see Workarounds); with neither it runs `claude` unchanged:
- git-bash: the script `shims\claude` in the install folder, first on `PATH`; runs the next `claude` on `PATH`, skipping its own folder, or fails with exit code 127 when there is none. Also covers scripts and Claude Code's own Bash tool.
- powershell, pwsh: the startup script (see Shell prompt) defines a `claude` function that runs the first `claude` application on `PATH`.
- cmd: started with `/K doskey claude=<launcher>claude<settings> $*` when either part applies — `<launcher>` = `"%SBX_CLAUDE_LAUNCHER%" ` when `claude-voice` is on, `<settings>` = ` --settings "%SBX_CLAUDE_SETTINGS%"` when the file was written; otherwise no macro. The launcher finds `claude` on `PATH` itself. A macro, not a `claude.cmd`: a batch file asks `Terminate batch job (Y/N)?` after Ctrl+C. Macros apply to typed commands only.

### Session start sequence

1. Start checks (see Start checks).
2. Proxied presets: start the session's proxy on a free loopback port.
3. Register the session, then create its session folder and `@session/` links (see Session folder).
4. Spawn the container: its first process is sbx itself, which creates the AppContainer temp folder (`%LOCALAPPDATA%\Packages\<moniker>\AC\Temp`) and then runs the shell — `GetTempPath` returns that folder whatever `TEMP` says, MXC doesn't create it, and the moniker is chosen inside the spawn call, so sbx outside the container would race the shell (S3, S4). sbx must not need the temp folder to start: its native libraries ship beside the exe, never unpacked at run time.
5. Attach: console inherited (`SpawnStdio.Inherit`) for cmd/powershell/pwsh; the VT relay to `ptybridge.exe` for git-bash.
6. Wait for the shell; stop the proxy; delete the session folder; return the shell's exit code.

### Data folder

sbx's own state: install marker (`installed.json`), entry files and profiles (`p\`), session records (`sessions\`), logs (`logs\`), user settings (`settings.json`, see User settings).
- `%LOCALAPPDATA%\sbx-data`, or the folder `SBX_DATA` names when set — for the system tests, so a run leaves the user's sandboxes alone.
- `SBX_DATA` not a full path → every command fails with `error: SBX_DATA must be a full path: <value>`, exit code 1.
- Keep an override short: profiles nest under it (see Sandbox profile).
- Never visible in a sandbox: the session environment starts from the logon environment (see Session environment), and the folder is in no grant.

### Sandbox profile

- `p\<id>\` in the data folder. `<id>`: a short hash of the normalized project folder and config path, so one sandbox always maps to one profile — two first starts racing each other share it. Short because the AppContainer temp folder nests ~150 characters deeper, and MSBuild fails past MAX_PATH (S3).
- Created at a sandbox's first start, with the standard profile folders.
- Deleting one never follows links.

### Session folder

Role: per-session folder that `@session/` names — state one session must not share with the sandbox's other sessions.

- Path: `s\<session id>\` in the sandbox profile. Inside the profile's `rw` grant, so no grant of its own. Not Windows' per-container `Packages\<moniker>\AC` folder: the moniker is chosen inside the spawn call, too late for links and environment.
- Create it after the session's record is written, before the container spawns; then make the `@session/` links in it.
- Delete it when the session ends — the shell exits, `sbx stop`, the session's stop event — after the container is gone. Never follow links: a junction goes as a link, a hardlink loses only its name.
- A file still locked → leave the folder, warning in the session log; the next prune retries.
- Prune at each session start, after the session's own folder exists: delete every other `s\<id>\` of this sandbox whose session isn't live (see Sessions in architecture) — leftovers of a killed session host or a failed delete. Check liveness per folder at delete time.
- `sbx rm` deletes it with the profile.

### History

One entry file per sandbox, `p\<id>.json` in the data folder, beside its profile folder — outside every grant (inside the profile, the sandbox could rewrite its own config path). Holds: project folder, config path, last start. The history is the set of entry files. Running state comes from live sessions, not from the files.

An entry naming another sandbox than the one being started (hash collision) → start refuses.

### Evidence

Stage references (S1–S9) point to `specs/mxc/experiment-feasibility/results.md`; spike references to `specs/mxc/spikes.md`.

### Tech stack

- C# / .NET 10, shipped as a self-contained single-file executable (+ MXC's native DLLs).
- `Microsoft.Mxc.Sdk` (1.2.0 at time of writing).
- TUI: Terminal.Gui v2.
- Proxy: in-process, per session.
- `ptybridge.exe`: C, built in MSYS2 (same runtime ABI as the bundle's).
- System tests: C# (xUnit), black-box against the installed tool — they launch `sbx.exe` only and don't reference the engine.

---

## Platform requirements

- Windows 11 with MXC's Process Isolation (native PSEC), minimum build per release ([MXC os-version-support](https://github.com/microsoft/mxc/blob/main/docs/backends/process-container/os-version-support.md), checked 2026-12-07):

  | Windows 11 release | minimum build (build.UBR) | update that brings it |
  | --- | --- | --- |
  | 24H2 | 26100.9278 | KB5120998 (August 2026) |
  | 25H2 | 26200.9278 | KB5120998 (August 2026) |
  | 26H2 | 26300.9550 | KB5124010 (September 2026) |
  | 26H1 | 28000.2804 | KB5120996 (August 2026) |

- Not Windows Server.
- Setup refuses Windows below build 26100 ([distribution](distribution/spec.md), Edge cases); the install step and `sbx start` refuse unsupported hosts with a one-line error naming the requirement: the build must be in the table at or above its minimum, and MXC must report its ProcessContainer backend available.

## Follow-ups

- Detached sessions — an agent that outlives its terminal (needs a background host process owning the container and a reconnectable pseudo-console).
- Loopback inside the container under `claude-api-only` (local servers, `dotnet test`, Playwright) — blocked by MXC's proxied mode (found on 1.1.0; 1.2.0's release notes list no change to it); revisit with a later MXC or a proxy-less preset pinned by IP.
- Custom network presets (user-defined domain allowlists).
- `environment` source from Windows Credential Manager.
- Credential relays, as VS Code Dev Containers do — the session's `sbx start` answers requests over named pipes only that session's container can open, so the secret store stays on the host (feasible: spikes, Credential relays):
  - git — a credential helper in the sandbox asks `sbx start`, which runs `git credential fill` on the host (Git Credential Manager: GitHub, Azure DevOps).
  - ssh-agent — `SSH_AUTH_SOCK` names a pipe relayed to the host's OpenSSH agent; the private key never enters the sandbox. Needs the host `ssh-agent` service running, and git pointed at Windows OpenSSH.
- Git bundle follow-ups (stable release, upstream patch, CI, licences): see [architecture](architecture.md), Git bundle.
- NativeAOT build (MXC SDK and Terminal.Gui support unverified).
- Unverified items: `gh` login inside a container; Fortran (oneAPI) build; sleep/resume of a physical machine with sessions running.

## Known limitations

Accepted trade-offs, not bugs.

- Folder names one level inside each folder on the path to a grant are visible (e.g. every project folder next to the current one, top-level entries of the host profile). Contents aren't. Folders created after a session starts aren't hidden until the next start.
- Plain-HTTP requests to the allowed certificate authorities (`claude-api-only`) can carry data in their path — a low-bandwidth exfiltration route. Accepted so revocation checks work.
- Loopback between processes of one container fails under `claude-api-only` (see Follow-ups).
- Closing the hosting terminal ends the session.
- ICMP doesn't work in the sandbox (`ping` fails, whatever the preset).
- Name lookups may leave the sandbox under every preset: Windows resolves names in its DNS Client service, outside the container, so data encoded in a looked-up name (`<data>.example.com`) can reach that domain's DNS server. Not verified.
- Hardlinked logins split from the host copy when a tool saves by atomic replace (see Mounts).
- Windows PowerShell 5.1's own web cmdlets (`Invoke-WebRequest`, `Invoke-RestMethod`) don't pick up the proxy under `claude-api-only` — .NET Framework reads WinINet's per-user setting, not MXC's WinHTTP proxy or `HTTPS_PROXY` — so without `-Proxy $env:HTTPS_PROXY` they fail. With it they work; tools run from 5.1 (curl, git) use the proxy as usual. pwsh needs no flag.
- pwsh from the Microsoft Store can't run in a sandbox; install PowerShell 7 from the MSI (see Shell).
- Claude Code's status line misses the sandbox tag when `claude` isn't started by name from the session's shell — by full path, from a batch file under cmd, as the launch command under cmd (doskey macros apply to typed commands only), by another program.
- git-bash: a `PROMPT_COMMAND` set in the user's bash startup files replaces sbx's — no prompt tag and no launch command then.
- A project's own status line (`.claude/settings.json`, `.claude/settings.local.json`) doesn't show in a sandbox: the tag and the user's status line replace it. The status line is blank, tag included, until the folder is trusted in Claude Code.
- MXC sends four required telemetry events per container that no setting turns off.
- Every sandbox process can record the default microphone — no capability, setting or preset blocks it (checked with a ProcessContainer with no capabilities: same audio as one granted `microphone`). Recorded audio leaves only where the network preset allows.
- Claude Code's `/voice` crashes `claude.exe` in a sandbox unless workaround `claude-voice` is on, and then only for `claude` started by name from the session's shell (see Workarounds).
- The host user's persistent environment variables are visible in the sandbox — in its environment, and in `HKCU\Environment`, which every AppContainer can read. Keep tokens out of them; give them through an `environment` file source.
- Windows itself lets every AppContainer write a few shared places — the Windows Error Reporting folders and `MapData` under `C:\ProgramData\Microsoft`, and about a dozen registry keys — so sandboxes can leave data there that other sandboxes can read ([appcontainer-default-access.md](mxc/appcontainer-default-access.md)).

## Non-goals

- Cross-platform support — Windows only.
- Replacing or extending idea_sandbox — clean break.
- Running untrusted code from unknown sources — this isolates *agents*, not arbitrary adversarial payloads.
- Hardened security against a determined attacker escaping the sandbox — the threat model is preventing accidental damage and data leakage, not defeating a skilled adversary.
- GUI (non-terminal) frontend.
- VM-based isolation.
- Remote sandbox management — all local.

## Out of scope

- Authenticated package feeds beyond what `environment` gives.
- GPU, DirectX, OpenGL in the sandbox.
- Attaching a debugger from outside the container.
- Surviving a reboot.
- Windows Server, ARM64, other Windows builds than Platform requirements.
