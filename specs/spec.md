# Windows Agent Sandbox — Spec

Status: approved
Last updated: 2026-10-02

## Goal

Give developers a self-service tool to run AI agents (starting with Claude Code) in isolated Windows environments with controlled filesystem access and network policies.

## Architecture

Two layers:

### Engine (backend)

- Role: manages the full sandbox lifecycle — register, start, stop, unregister — and all underlying Windows primitives.
- Holds: sandbox registry (which sandboxes exist, their state), config parsing, per-sandbox account management, sandbox token creation, bind link setup, ACL management, WFP rule management, proxy management.
- Interface: Python library API + CLI.
- Must not depend on: TUI or any specific frontend.

### TUI (frontend)

- Role: fullscreen terminal UI for interactive sandbox management.
- Holds: sandbox list view, status display, start/stop controls, config editing.
- Depends on: engine (as a library).
- Must not depend on: Windows primitives directly — all sandbox operations go through the engine.

## Sandbox lifecycle

1. Install (one-time) — engine creates the local group `sbx-users`, locks the system-writable directories (see System paths read-only), grants the group read+execute on the Python installation and the sbx package (the runner executes them as the sandbox's account), configures WFP rules scoped to the group. Requires elevation. Uninstall revokes the grants.
2. Init — `sbx init` scaffolds a `.sandbox/config.json` with defaults. User edits it.
3. Register — engine creates the sandbox's own local account `sbx-<name>` (see User accounts), sets up bind links and ACLs on mount targets for that account, stores sandbox metadata. Requires elevation.
4. Start — engine brings the sandbox up to date if it isn't running (see Start reconciliation), then re-invokes itself as the sandbox's account (via `CreateProcessWithLogonW`), strips that token's privileges, and launches an interactive shell under it. The user launches agents or other tools from within this shell. Requires elevation only when reconciliation has mounts to repair — one UAC prompt per start at most.
5. Stop — engine terminates all of the sandbox's sessions.
6. Unregister — engine removes bind links, ACLs, the sandbox's account with its profile and stored credentials, and the sandbox metadata. Requires elevation.
7. Uninstall — engine unregisters all sandboxes, stops the proxy, removes the group, the install-time ACLs, WFP rules. Requires elevation.

## Configuration

Project-local JSON config file (`.sandbox/config.json` in the project root). Devcontainer-inspired structure.

```json
{
  "mounts": [
    {
      "source": ".",
      "target": "repo"
    },
    {
      "source": "~/.config/some-tool.json",
      "target": "config/some-tool.json"
    }
  ],
  "network": "claude-api-only"
}
```

Mount semantics:
- `source` — absolute path on the host (or `.` for project root, `~` for host user's home). The project root is the folder given to `sbx register` — also when `--config` points elsewhere.
- `target` — relative path under the sandbox workspace, a folder in the sandbox account's profile. `"repo"` resolves to `<profile>\<sandbox-name>\repo`, typically `C:\Users\sbx-<name>\<name>\repo`.
- Supports both folders and individual files.
- Target names must be unique within a config. Duplicate targets are rejected at parse time.

### Shell

Configurable per sandbox via the `"shell"` key. Default: `"git-bash"`.

Options:
- `git-bash` (default) — `C:\Program Files\Git\bin\bash.exe`.
- `cmd` — `cmd.exe`.
- `powershell` — `powershell.exe` (Windows PowerShell 5.1).
- `pwsh` — `pwsh.exe` (PowerShell 7+).

Shell availability is checked at install time. Install reports any missing shells as warnings (since the user may not need all of them). Start refuses to launch if the configured shell is not found.

### Network presets

- `none` (default) — no TCP or UDP from the sandbox's own processes. Traffic Windows sends on their behalf still leaves — see Known limitations.
- `claude-api-only` — allowlists `api.anthropic.com` and related Anthropic domains, plus plain-HTTP requests to the certificate authorities that serve their certificates, so revocation checks pass (see Network mechanism).
- `all` — no restrictions.

Preset list is extensible — users will be able to define custom domain allowlists in a later iteration.

## Filesystem isolation

Each sandbox runs as its own local user account. The sandbox can only access its own mounts (read+write), its own profile, and what a standard user may on the system (system paths read-only). Sandbox A cannot read or write sandbox B's files, open its processes, or signal them.

Isolation is via separate accounts, not restricted tokens — see Why one account per sandbox.

Each sandbox has its own profile: HOME, TEMP, tool logins and caches, `git config --global` belong to that sandbox and aren't shared with other sandboxes.

See Filesystem mechanism for implementation details.

## Network isolation

Fail-safe by design — three layers all default to "no network":

1. WFP blocks all egress sent by any sandbox account except loopback to the proxy port.
2. A local proxy enforces per-sandbox domain filtering. Defaults to deny-all.
3. Each sandbox process is pointed at the proxy: the `HTTPS_PROXY` env var, and the sandbox account's Windows proxy setting (for tools on Windows' own HTTP stack, and certificate revocation checks).

If the proxy crashes or the agent ignores the proxy, WFP blocks all direct TCP/UDP. Multiple sandboxes with different network presets run concurrently — the proxy differentiates by PID.

See Network mechanism for implementation details.

## User-facing behaviour

### CLI (engine)

```
sbx install                 # one-time setup (elevated)
sbx init                    # scaffolds .sandbox/config.json in current directory
sbx register [path] [--config file] [--name alias]
                            # sets up the sandbox for project folder [path] (default: current dir)
                            # from <path>\.sandbox\config.json, or from --config (elevated)
sbx start [name]            # opens an interactive shell inside the sandbox; brings it
                            # up to date first (elevated when mounts need repair)
sbx stop [name]             # terminates all of the sandbox's sessions
sbx unregister [name]       # tears down sandbox (elevated)
sbx list                    # shows all sandboxes and their state
sbx status [name]           # detailed status of one sandbox; when running, per session: runner PID + live Job Object members
sbx uninstall               # removes all sandbox infrastructure (elevated)
```

`sbx start` with non-console stdin (pipe or file) relays it to the shell and exits with the shell's exit code — makes the sandbox scriptable and system-testable. Line endings become Enter (CR). When stdin runs out, sbx types `exit` at the shell — a console has no end-of-input.

`[name]` — optional sandbox name (alias), project path, or the sandbox's config file path. Defaults to the current directory.

`sbx start` never registers a sandbox. On a project folder with no sandbox it gives a one-line error pointing to `sbx register`.

`sbx start` on a running sandbox prints `sandbox already running. attaching to it..`, waits 1 s, then opens another session — a new runner and shell in the same sandbox (same account, mounts, network preset). Sessions are independent: exiting one leaves the others running.

An unknown name or path is reported as a one-line error with a non-zero exit code — never a Python traceback. So is a sandbox that fails to start after the runner launched (e.g. the shell can't be created): `sbx start` names the runner log, `C:\Users\Public\sbx-runner.log`, instead of returning silently.

`sbx register` takes a project folder. Passing a file there is a one-line error that points to `--config`. Name defaults to the folder name; `--name` overrides.

Sandbox names — the sandbox's account is `sbx-<name>`, and Windows caps local account names at 20 characters, so:
- At most 16 characters.
- Letters, digits, `-`, `_`, `.` only; not starting or ending with `.`.
- Unique case-insensitively — account names are (`MyProj` and `myproj` clash).
- `sbx register` refuses a name that breaks a rule — including the folder-name default — with a one-line error naming the rule and pointing to `--name`.

`register` is distinct from `start`, because register creates the sandbox's account, stores data about the sandbox and sets up its bind links and ACLs, which need a sibling cleanup command (`unregister`). Neither touches the project's files.

#### Start reconciliation

Checks `sbx start` runs on an existing, not-running sandbox before launching. Make each check cheap and unprivileged; batch every repair into one elevated call.
- Refuse with a one-line error pointing to `sbx install` when install hasn't run.
- Refuse, naming the mount, when a mount source doesn't exist.
- Diff the config's mounts against the stored mount metadata; apply added, removed and changed mounts.
- Re-grant the sandbox account's ACE on any source missing it — deleting and re-cloning a folder drops it.
- Re-create any bind link that isn't live — bind links don't survive a reboot (see Assumptions validated).
- Refuse when the configured shell isn't found (see Shell).

Network and shell need no reconciliation — `sbx start` reads them from the config on every launch, and WFP rules are install-time and shared.

Attaching to a running sandbox skips reconciliation — changing mounts under a live session would pull files out from under it. When the config's mounts differ from the stored ones, print a one-line warning that they apply once all sessions end. Network and shell still come from the current config, per session.

#### Terminal

`sbx start` with a console embeds the sandboxed shell as a real terminal — the shell sees a console, not pipes. From the user's side it behaves like the shell run directly:
- Typed characters echo as typed; Backspace, arrow keys, command history and Tab completion work as the shell provides them.
- Colour and cursor escape sequences from the sandbox render in the host terminal; full-screen programs (editors, Claude Code's interactive UI) work.
- Ctrl+C goes to the sandboxed shell (interrupts the running command); the host `sbx start` and the session keep running.
- Resizing the host window resizes the sandbox's terminal.
- When the shell exits, `sbx start` restores the host console's modes and returns the shell's exit code.
- Host terminal without VT input support → degrade: output still renders; basic typing works, keys that need VT input (function keys, mouse) may not.

The tool runs unprivileged. Operations that need admin (account creation and deletion, bind links, WFP rules, ACLs) request elevation for just that action via UAC prompt. The user never has to launch the whole tool as admin.

### TUI

Fullscreen terminal application showing:
- List of configured sandboxes with status (registered/running/stopped).
- Start/stop controls.
- Details in `specs/tui/spec.md`.

## Edge cases

- Source path in a mount doesn't exist → refuse to register or start, report which mount failed.
- Bind link target already exists (e.g. leftover from a crashed unregister) → clean it up, log a warning.
- Unregistering a running sandbox → stop all its sessions first, then unregister.
- Multiple sandboxes mounting the same source folder → allowed (one ACE per sandbox account, independent bind links).
- Account `sbx-<name>` already exists at register → if sbx created it (its comment marks it as an sbx sandbox account) and no sandbox record uses it, it's a leftover from a crashed unregister: delete it with its profile, then register. Otherwise refuse with a one-line error naming the account.
- Register fails after the account was created → delete the account and its profile again; nothing is left behind.
- Sandbox name collision (two projects with the same directory name, or names differing only in case) → refuse registration, user must supply `--name` with a different alias.
- Folder name not a valid sandbox name (too long, forbidden character) → refuse registration, naming the rule and `--name`.
- `sbx register` on a project folder that already has a sandbox (any name) → refuse with a one-line error until decided (see Follow-ups).

---

## Technical design

Internal mechanisms — how the engine implements filesystem and network isolation.

### Definitions

- Sandbox account — a local Windows user `sbx-<name>`, one per sandbox, created at register and deleted at unregister. Every shell of that sandbox runs as it.
- Restricted token — a Windows security token carrying a RestrictedSids list; every access check must pass a second time against that list. sbx no longer uses them (see Why one account per sandbox).
- Schannel — Windows' built-in TLS implementation, used by System32 `curl.exe`, PowerShell, .NET, WinHTTP/WinINet, and Git's default backend.
- Revocation check — a TLS client asking the certificate authority whether a certificate was revoked, via CRL (revocation list) or OCSP (responder) URLs in the certificate; plain HTTP.
- Bind link — a transparent filesystem path redirection provided by the Windows Bindlink API (`bindflt.sys` minifilter). The process sees files at a virtual path; the real files live at a backing path. No file duplication. Requires Windows 11 build 25314+.
- WFP — Windows Filtering Platform. Kernel-level network filtering that can scope rules by user SID.
- SNI — Server Name Indication. A field in the TLS handshake that contains the target domain name. The proxy inspects this to enforce domain allowlists without decrypting traffic.

### Filesystem mechanism

One local account per sandbox; ordinary NTFS ACLs (permission lists) grant each account its own mounts.

#### Why one account per sandbox

Decision (2026-10-02): replace the shared `sbx-user` + per-sandbox restricted tokens with one account per sandbox, and drop RestrictedSids.
- Why — Schannel refuses any token with RestrictedSids, whatever the list holds and even when write-restricted, so under restricted tokens no Windows-native TLS works in a sandbox: Windows PowerShell, .NET, WinHTTP/WinINet, System32 curl, Git's default backend. No ACL grant fixes it — Schannel touches no file or registry key while refusing (notes.md, Schannel spike).
- Without RestrictedSids, the account is the only isolation boundary left, so each sandbox needs its own. Tested: with no RestrictedSids, all three Schannel clients complete TLS through the proxy and the allowlist still holds; two accounts can't read each other's folders, end each other's processes, or signal each other's git-bash; HOME/TEMP differ; a firewall rule naming the group covers both; first logon 0.5–0.7 s (notes.md, user-per-sbx phases 1, 2, 2b).
- Also gained — separate profiles (logins, caches, TEMP no longer shared), no cross-sandbox Cygwin signalling (git-bash objects named only the shared account), a simpler boundary around the runner.
- Rejected:
  - ACL grants on whatever Schannel needs — nothing to grant (above).
  - Write-restricted tokens — Schannel refuses those too.
  - AppContainer — much stricter environment; git-bash/Cygwin likely won't run; larger change.
  - Keeping the limitation — leaves the tools above unusable in sandboxes.
- Cost — one account and profile per sandbox (hidden from sign-in, removed at unregister); per-sandbox setup (logins, `git config --global`) is no longer shared; managed machines' group policy may forbid creating local accounts (checked with `poc/user_per_sbx_policy_check.py`).

#### User accounts

- Name `sbx-<sandbox-name>` (see Sandbox names), local, member of `sbx-users`, random password that never expires and the account can't change, comment marking it as an sbx sandbox account.
- Hidden from the sign-in screen (`Winlogon\SpecialAccounts\UserList`).
- Created at register; its profile is created there too, by a first logon, so start never waits for it.
- Credentials stored DPAPI-encrypted per sandbox, read by the engine at start time.
- Deleted at unregister and uninstall, with its profile and stored credentials.

#### Sandbox token

Every shell, git-bash included, runs under the sandbox account's own token with `DISABLE_MAX_PRIVILEGE` (all privileges stripped except SeChangeNotifyPrivilege) and no RestrictedSids.

#### Mount setup

- Mount targets appear as bind links in the sandbox account's profile, under a per-sandbox subdirectory (`<profile>\<sandbox-name>\`).
- Each mount's backing path gets one read+write ACE for the sandbox account. Another sandbox's account has no ACE there.
- Unregister removes that ACE.
- The engine manages bind links and ACLs during sandbox register, start (reconciliation) and unregister.

#### System paths read-only

`BUILTIN\Users` may create files in `C:\Windows\Temp` and `C:\ProgramData`, and INTERACTIVE may in `C:\Users\Public`. Install adds a non-inherited deny ACE (create file, create folder) for `sbx-users` on all three; uninstall removes it. Sandboxed tools use their own account's TEMP instead.

### Network mechanism

Group-scoped WFP backstop, proxy-based policy. Fail-safe by design — three layers all default to "no network".

#### Layers

1. WFP — static rules scoped to the `sbx-users` group block all egress sent by its members — every sandbox account — except loopback to the proxy port. The proxy listens on a fixed loopback port (47480) so the rule, installed once at install time, can name it. Always on, never changes per sandbox; new sandbox accounts are covered by joining the group. This is the backstop — if the proxy is down or a tool ignores the proxy settings, traffic is blocked.
2. Proxy — a local proxy on loopback that enforces per-sandbox domain filtering: TLS SNI inspection for `CONNECT` tunnels, the request's host for plain-HTTP `GET`s. No TLS interception. Defaults to deny-all when no policy is configured, with one exception: plain-HTTP `GET` to the certificate authorities' hosts passes for a caller outside every sandbox's Job Object. Windows checks certificate revocation for Schannel inside `lsass` (SYSTEM), which isn't in any job but uses the sandbox account's Windows proxy setting. Every session, `none` included, registers its Job Object with the proxy, so a sandbox's own processes are never "outside".
3. Proxy settings — on each start, the shell gets `HTTPS_PROXY` (tools with their own HTTP stack: Node, Python, Git, curl), and the runner sets the sandbox account's Windows proxy (WinINet per-connection settings, through `InternetSetOption` — writing the registry values alone doesn't take). Windows' own HTTP stack (Windows PowerShell, .NET Framework, WinHTTP/WinINet) and certificate revocation checks follow the Windows setting, not `HTTPS_PROXY`.

#### Per preset

- `none` — no `HTTPS_PROXY`; the Windows proxy set to direct. WFP blocks all direct TCP/UDP egress. The session is still registered with the proxy, under a deny-everything policy, so a tool that connects to the proxy port anyway is refused.
- `claude-api-only` — proxy allowlists `api.anthropic.com` (and related Anthropic domains) for `CONNECT`, and plain-HTTP `GET` to the certificate authorities serving those domains — `pki.goog`, `digicert.com`, `lencr.org` and their subdomains (as of 2026-10-02; revisit when a domain changes CA). Both proxy settings point at the proxy.
- `all` — proxy forwards everything, `CONNECT` and plain HTTP. Both proxy settings point at the proxy.

#### Safe defaults

- Proxy default policy: deny all. Explicit opt-in required per preset.
- No `network` key in config: treated as `none`.
- Proxy crash or unavailability: WFP blocks all direct TCP/UDP — sandbox falls back to no network automatically.

#### Per-sandbox policy routing

The proxy runs on a single port. All sandboxes share the same `HTTPS_PROXY` address. The proxy differentiates by looking up the source PID of each incoming connection (via `GetExtendedTcpTable`), mapping it to a sandbox (the engine registers which PIDs belong to which sandbox), and applying that sandbox's network policy.

Multiple sandboxes with different network presets run concurrently — the proxy routes per-PID, WFP provides a uniform backstop.

Control channel — Windows Firewall doesn't filter loopback, so sandboxes can reach the proxy's control port. Every control command must carry a random secret the proxy generates at startup and writes to its PID file in the host user's `%LOCALAPPDATA%\sbx`, which sandboxes can't read.

### Process launch mechanism

Command runner pattern — avoids elevation for launching and stopping shells.

1. Engine CLI (unprivileged) calls `CreateProcessWithLogonW` to re-invoke itself as the sandbox's account with an internal `_run` subcommand, passing the sandbox name.
2. The re-invoked instance (the "runner") is now running as the sandbox account with its full token. It sets the account's Windows proxy for this start's preset (see Network mechanism), opens its own process token and calls `CreateRestrictedToken` with `DISABLE_MAX_PRIVILEGE` and no RestrictedSids (see Sandbox token).
3. The runner calls `CreateProcessAsUser` with that token to spawn the configured shell. This works without special privileges because the token is derived from the runner's own logon session.
4. The runner stays alive to relay I/O between the engine CLI and the sandboxed shell, and exits when the shell exits.

Terminal — the runner creates a ConPTY (Windows pseudo-console: gives a process a real console while exposing its I/O as a VT byte stream on a pipe pair) under its own full token, and launches the shell attached to it. VT — in-band escape sequences for cursor, colour and screen control.
- Pass the HPCON by value in `PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE`, and launch the shell with `STARTF_USESTDHANDLES` and NULL std handles — a child that inherits std handles writes there instead of to its pseudo-console (see notes.md).
- The engine↔runner named pipes carry VT bytes both ways; relays use blocking reads, no polling.
- Host side: save the console modes, enable VT input on the console input and VT processing on the output, keep processed input off (Ctrl+C travels as a byte), read `INPUT_RECORD`s and forward key events as VT bytes; restore modes in a `finally` — a console left in VT input mode stays broken.
- Resize: the host sends a private OSC sequence, `ESC ] 9999 ; <cols> ; <rows> BEL`, on the input pipe; the runner strips it and calls `ResizePseudoConsole`. Initial size travels on the runner's command line.
- Non-console stdin (scripts, system tests) is relayed into the pseudo-console input unchanged.

Environment — nothing from the host crosses into the sandbox. The runner is started with no environment block, so it gets the sandbox account's profile environment; the engine passes the proxy port on the runner's command line. The shell's environment is the account's default block (`CreateEnvironmentBlock`: its own TEMP, USERPROFILE, APPDATA) plus `HTTPS_PROXY` when the preset has one. The shell starts in the sandbox workspace, `<profile>\<sandbox-name>`.

Kernel-object security — no sandbox object has a NULL DACL.
- Shell process and its token: full access for SYSTEM and the sandbox account; query/synchronize (process) or query (token) for Everyone, so the host can verify owner and elevation. The token's default DACL is the shell process's DACL, so the shell's children are fully reachable by the same sandbox and no other, and queryable by the host — the proxy opens a connecting process to find its Job Object. Processes Cygwin (git-bash) creates get Cygwin's own DACLs, which the host can't open; native programs started from git-bash get ours.
- Runner and pseudo-console host: after building the shell's token and the pseudo-console, and before the shell exists, the runner sets its own process, thread, token and default DACLs — and the same for the pseudo-console's conhost, its child — to SYSTEM and the host user, plus an `OWNER RIGHTS` entry granting nothing. Both hold the account's unprivileged-but-unstripped token; the shell runs as the same account and owns those objects, and `OWNER RIGHTS` takes away the owner's implicit right to read and rewrite their DACLs. The lock comes last because creating the shell's token and the pseudo-console both reopen objects the runner creates, which the locked default DACL denies.
- Job Object: one per session. SYSTEM and the host user only (stop, status, proxy lookups). The runner keeps its own handle; the shell inherits none.
- Engine-runner I/O pipes: per session. SYSTEM and the host user full, the sandbox account read/write, one instance each, random name suffix passed on the runner's command line, so nothing can connect before the runner does.

### Assumptions validated

All PoCs pass on Windows 11 build 22621. Code in `poc/`.

- Bindlink cross-user behaviour — **confirmed**. A bind link created by an admin (via `BfSetupFilter`) is visible and functional for a different local user account. The sandbox user can read and write through the link; writes land in the backing directory.
- Bind links don't survive a reboot — **confirmed** (`poc/poc3_bindlink_reboot.py`, see notes.md). Microsoft documents this for `CreateBindLink` (a bind link lasts "until it is deleted by calling RemoveBindLink, or until the system is shut down" — [CreateBindLink](https://learn.microsoft.com/en-us/windows/win32/api/bindlink/nf-bindlink-createbindlink)); the spike confirms it for `BfSetupFilter` with flags 0. A live link's virtual path has the backing dir's file ID (`st_ino`, `st_dev`); a dead one is the placeholder dir with its own. An unprivileged host process can stat both.
- Restricted token + bind link interaction (restricted-token model, superseded by per-sandbox accounts) — **confirmed**. A fully restricted token (not WRITE_RESTRICTED) with a synthetic SID in `RestrictedSids` can read and write through bind links when the backing path has an ACE for that SID. Access to paths without a matching ACE is correctly denied.

### API findings from PoCs

Discoveries that affect the engine implementation:

- Use `BfSetupFilter`/`BfRemoveMapping` from `bindfltapi.dll` — the lower-level bind filter API available on build 22621+. The higher-level `CreateBindLink`/`RemoveBindLink` (in `KernelBase.dll`) require build 25314+.
- `BfRemoveMapping` takes two parameters `(HANDLE JobHandle, LPCWSTR VirtualizationRootPath)`, matching `BfSetupFilter`. Pass `NULL` for a global (non-job-scoped) mapping.
- (Restricted-token model.) Use the Win32 ACL API (`SetEntriesInAcl` + `SetNamedSecurityInfo`) for synthetic SIDs — `icacls` rejects non-account SIDs with `ERROR_NONE_MAPPED` (1332). The `*S-1-...` syntax only works for SIDs that resolve to a known account.
- (Restricted-token model, superseded.) `CreateRestrictedToken` with `DISABLE_MAX_PRIVILEGE` and a `RestrictedSids` list containing `[per_sandbox_sid, BUILTIN\Users]` produces the correct access behaviour: the per-sandbox SID gates mount access, while `BUILTIN\Users` allows read access to system paths whose DACLs grant the Users group.

### Tech stack

- Python — engine library, CLI, and TUI.
- TUI framework — see architecture.md.
- Windows APIs via ctypes — bind filter (`BfSetupFilter`/`BfRemoveMapping`), user account management (`NetUserAdd`/`NetUserDel`), NTFS ACLs (`SetEntriesInAcl`/`SetNamedSecurityInfo`), privilege-stripped tokens (`CreateRestrictedToken`), WinINet proxy settings (`InternetSetOption`), WFP rules.
- Local proxy — implementation TBD (could be a lightweight Python HTTPS proxy or an existing tool like `mitmproxy` in transparent mode).

---

## Follow-ups

- Custom network presets (user-defined domain allowlists in config).
- TUI detailed design and interaction spec.
- Proxy implementation choice.
- Whether the engine should support "hot" config changes (modify mounts on a running sandbox) or keep applying them once all sessions end.
- `sbx register --name foo` on a project folder that already has a sandbox under another name — rename it, or keep refusing.
- Log capture and forwarding from sandbox processes.

## Known limitations

Accepted trade-offs, not bugs.

- Plain-HTTP requests to the allowed certificate authorities (`claude-api-only`) can carry data in their path — a low-bandwidth exfiltration route like DNS below. Accepted under the threat model (see Non-goals) so revocation checks work.
- Egress not sent as a sandbox account escapes WFP, whatever the preset — the rules match only traffic carrying a sandbox account's identity. Two paths confirmed: ICMP echo (`ping` gets replies), and DNS resolved by the Dnscache service (`Resolve-DnsName`, `getaddrinfo`), which also allows low-bandwidth exfiltration via lookups. Direct UDP (`nslookup <name> 8.8.8.8`) is blocked. Accepted under the threat model (see Non-goals). Found empirically on Windows 11 22621; that both go out under a system identity is inferred, not documented.

## Non-goals

- Cross-platform support — Windows only.
- Replacing or extending idea_sandbox — clean break.
- Running untrusted code from unknown sources — this isolates *agents*, not arbitrary adversarial payloads.
- Hardened security against a determined attacker escaping the sandbox — the threat model is preventing accidental damage and data leakage, not defeating a skilled adversary.
- GUI (non-terminal) frontend.
- Container or VM-based isolation.
- Remote sandbox management — all local.
