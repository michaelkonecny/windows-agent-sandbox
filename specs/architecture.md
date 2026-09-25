# Architecture — Windows Agent Sandbox

Status: approved. Last synced with the implementation 2026-09-23 (system tests 73-99). Sessions and start reconciliation specced 2026-09-25, not yet implemented.
Source of truth for structure; the project spec (./spec.md) owns what the product does.

Terminology:

- engine — the Python library that manages the full sandbox lifecycle; no UI.
- runner — the engine re-invoked as the sandbox user; creates the restricted token and spawns the shell. An internal subprocess, not a separate binary.
- restricted token — a Windows token with a `RestrictedSids` list that gates every access check (see spec, Definitions).
- synthetic SID — a fabricated SID placed in a restricted token to limit access to explicitly ACL'd resources.
- store — persistent JSON file tracking all sandbox metadata across projects.
- elevation helper — a subprocess spawned with UAC (`runas` verb) to perform privileged operations.
- session — one runner + shell pair, started by one `sbx start`. A running sandbox has one or more; each has its own Job Object and pipes.
- reconciliation — the checks and repairs `sbx start` runs on a not-running sandbox before launching (see spec, Start reconciliation).

## Principles

- Fail-safe — every default denies access. Network: deny-all. Filesystem: restricted token blocks everything not explicitly granted. A missing config key means maximum restriction.
- Least privilege — the engine runs unprivileged. Only bind links, ACLs, WFP rules, and user management elevate, and only for the duration of that operation.
- Single responsibility per module — each module owns one Windows primitive or one domain concept. A likely change (e.g. swapping the proxy implementation, adding a new shell) touches one module.
- No abstraction without a second consumer — the winapi layer wraps ctypes once; everything else calls it directly. No intermediate "platform" layer.
- Process boundaries are trust boundaries — the runner runs as `sbx-user`, the shell runs under a restricted token. Code on each side of that boundary trusts nothing from the other side except the defined contract.

## Runtimes

Five process roles, four alive during a running sandbox:

- Engine CLI — Python, runs as the host user (unprivileged). Entry point for all commands. During `start`, stays alive to relay I/O between the terminal and its session's runner; exits when that shell exits.
- Runner — one per session. Python (the engine re-invoked with `_run`), runs as `sbx-user` with an unrestricted token and `sbx-user`'s own profile environment (nothing inherited from the host). Lives while the sandboxed shell is alive. Creates the restricted token, then locks its own process, thread and token DACLs to SYSTEM + host user, spawns the shell inside a Job Object, relays I/O, exits with the shell's exit code.
- Proxy — Python async process on loopback, runs as the host user. Long-lived: started on first sandbox start if not already running, self-terminates after 60s idle, stopped by `uninstall`. Fixed proxy port 47480 (named by the static firewall rule), multiplexes per sandbox via Job Object membership. Control port is dynamic and authenticated.
- Elevation helper — Python (the engine re-invoked with an internal elevation subcommand), runs elevated via UAC. Transient: performs one privileged operation and exits. Communicates result back to the unprivileged engine via a temp file.
- Sandboxed shell — one per session. The user's configured shell (bash, cmd, etc.), runs under the restricted token inside its runner's Job Object, started in the sandbox workspace with `sbx-user`'s environment block plus `HTTPS_PROXY`. All child processes inherit job membership. The engine doesn't own this process's internals — it just launches and monitors it.

During a running sandbox: per session Engine CLI + Runner + Shell (and its children), plus one shared Proxy = 4+ processes. Between sessions: 0-1 (proxy during idle timeout).

Constraint forcing this topology: `CreateProcessAsUser` with a derived restricted token works without elevation only when called from the same logon session. That requires the runner to already be running as `sbx-user`.

## Modules

Twelve modules in three layers.

Utility layer (no sandbox domain knowledge):
- winapi

Core layer (sandbox domain, no UI):
- config, store, identity, mounts, tokens, network, process, elevation, proxy

Entry points:
- engine, cli

### winapi

Role: thin ctypes wrapper over every Win32 API the engine needs.

- Holds: DLL bindings, struct definitions, constants, low-level helper functions (SID allocation, handle management). Covers: bind filter, user and local-group management, profiles (`DeleteProfileW`, `CreateEnvironmentBlock`), SIDs, ACLs (propagating via `SetNamedSecurityInfo`, non-propagating via `SetFileSecurity`), SDDL security descriptors for kernel objects, restricted tokens, process creation, Job Objects (`CreateJobObject`/`AssignProcessToJobObject`/`IsProcessInJob`/`TerminateJobObject`/process-ID list), ConPTY (`CreatePseudoConsole`/`ResizePseudoConsole`/`ClosePseudoConsole`), named pipes, DPAPI, TCP table (`GetExtendedTcpTable`).
- Notes: evolved from `poc/winapi.py`. Pure functions and stateless calls — no sandbox concepts leak in. Adding a new Win32 call means adding it here, nowhere else.
- Depends on: nothing (leaf module).

### config

Role: load, validate, and resolve a project's `.sandbox/config.json`.

- Holds: JSON schema validation, path resolution (`.` → project root, `~` → host home), mount source existence checks, mount target uniqueness validation, shell executable lookup, network preset resolution, default config scaffolding.
- Notes: returns a frozen dataclass. All paths are resolved to absolute paths at parse time. Duplicate mount targets are rejected at parse time. Invalid config raises with a clear message naming the offending key. `scaffold_config` writes a `.sandbox/config.json` with commented defaults; refuses if the file already exists.
- Depends on: nothing (reads/writes files, pure logic).

### store

Role: persist and query sandbox metadata across all projects.

- Holds: sandbox records (name, state, synthetic SID string, config path, live sessions, creation time), CRUD operations, state transitions.
- Notes: JSON file in `%LOCALAPPDATA%\sbx\sandboxes.json`. File-locked on write to handle concurrent CLI invocations. Each record is keyed by project path (one sandbox per project). Name is a display alias for easier lookup, defaults to the project directory name. Names must be unique across all sandboxes — `add()` rejects a duplicate name and the user must supply `--name` with a different alias. Uniqueness matters because the name determines the bind link directory (`C:\Users\sbx-user\<name>\`). State is `running` while the record holds at least one session; the engine prunes sessions whose runner is gone (host CLI killed, reboot) before reading state. A stored state of `created` (from before the register rename) reads as `registered`.
- Depends on: nothing (reads/writes a JSON file).

### identity

Role: manage the shared sandbox user account, its group, credentials, install-time ACLs, and synthetic SIDs.

- Holds: user creation/deletion (`NetUserAdd`/`NetUserDel`) including its profile, the `sbx-users` local group (sole member `sbx-user`), credential generation, DPAPI-encrypted credential storage/retrieval, runner access grants (read+execute for `sbx-user` on the Python installation and the sbx package), system-dir lock (non-inherited deny create-file/create-folder for `sbx-users` on `C:\Windows\Temp`, `C:\ProgramData`, `C:\Users\Public`), synthetic SID generation, SID serialization to/from string form, install check (`sbx-user` and credentials present).
- Notes: credentials stored in `%LOCALAPPDATA%\sbx\credentials.json` (DPAPI-encrypted, readable only by the host user). Synthetic SIDs are random under authority `{0,0,0,0,0,42}` with 4 sub-authorities — collision probability is negligible but checked on generation.
- Depends on: winapi (user management, SID, DPAPI APIs).

### mounts

Role: set up and tear down filesystem isolation for a sandbox.

- Holds: bind link creation/removal (`BfSetupFilter`/`BfRemoveMapping`), ACL management on backing paths (grant per-sandbox SID and the `sbx-users` group via `SetEntriesInAcl` + `SetNamedSecurityInfo`), ACL cleanup on unregister, reconciliation (`inspect` finds drift unprivileged, `repair` fixes it elevated).
- Notes: two ACEs per backing path — the per-sandbox SID passes the restricted-SID check, the group passes the normal check; the account SID itself can't be used because every sandbox's RestrictedSids contain it. Unregister removes the group ACE only when no other sandbox's mount metadata names the same source. All operations except `inspect` require elevation — callers must go through the elevation module. `inspect` compares the config's mounts with the stored mount metadata, reads each source's DACL for the two ACEs, and checks each bind link is live — the virtual path's `(st_ino, st_dev)` equals the source's (see Resolved decisions). A changed mount (same target, new source) is a remove plus an add. Bind link virtual paths live under `C:\Users\sbx-user\<sandbox-name>\`. Leftover bind links from a crashed unregister are detected and cleaned up.
- Depends on: winapi (bind filter, ACL APIs).

### tokens

Role: create restricted tokens for sandbox processes.

- Holds: restricted token creation (`CreateRestrictedToken` with `DISABLE_MAX_PRIVILEGE`), RestrictedSids list assembly, token and shell-process DACLs.
- Notes: called by the runner (inside the `sbx-user` logon session), not by the engine CLI directly. The token is a primary token suitable for `CreateProcessAsUser`. One token shape for every shell, git-bash included. RestrictedSids: per-sandbox SID, `BUILTIN\Users`, `Everyone`, the runner's logon SID (desktop access for `user32` init; unique per runner logon), the `sbx-user` account SID (Cygwin names only the account in its own objects' DACLs; also HOME/TEMP). Token object, default DACL and shell process get explicit DACLs: full access for SYSTEM, the logon SID and the sandbox SID; query (token) or query/synchronize (process) for Everyone.
- Depends on: winapi (token APIs, SID APIs).

### network

Role: manage WFP rules and the proxy lifecycle.

- Holds: firewall rule installation/removal (PowerShell `New-NetFirewallRule` with a `-LocalUser` SDDL scoped to `sbx-user`'s SID: block all egress, allow TCP to 127.0.0.1:47480), proxy start/stop, PID→policy registration/deregistration with the proxy.
- Notes: rules are static — installed once during `install`, removed during `uninstall`. They never change per sandbox. Per-sandbox network policy is purely a proxy concern. Windows Firewall doesn't filter loopback, so the allow rule is belt-and-braces and the control port is reachable from sandboxes (hence its secret). The proxy is started lazily on first `start` if not already running; `stop_proxy` (used by `uninstall`) stops it over the control channel, terminating it if it doesn't exit.
- Depends on: winapi (process liveness), proxy (lifecycle management).

### process

Role: launch and manage sandboxed shell processes via the command runner pattern, with full interactive terminal support via ConPTY.

- Holds: runner launch (`CreateProcessWithLogonW` to re-invoke engine as `sbx-user`), named Job Object creation, ConPTY pseudo-console creation and management, engine↔runner named pipes, I/O relay between the CLI terminal and the runner's PTY, live PID listing (Job Object process-ID list), process termination, re-invocation command line construction.
- Notes: the runner is launched with no environment block (so it gets `sbx-user`'s profile env), with the sbx package root as working directory (so `-m sbx` resolves), and with sandbox name, SID, shell, proxy port, pipe-name nonce and host SID on its command line. The nonce is per session. The engine creates two named pipes (`\\.\pipe\sbx-<name>-<nonce>-in|out`, single instance; SYSTEM + host full, `sbx-user` read/write). The runner creates a named Job Object (`Global\sbx-job-<sandbox-name>-<nonce>`, kill-on-close; SYSTEM + host user only), builds the restricted token, locks itself, creates a ConPTY, then creates the shell suspended — attached to the pseudo-console, assigned to the job — and resumes it. The Job Object ensures all child processes (anything the user launches from the shell) inherit membership — this is how the proxy identifies which sandbox a connecting process belongs to. ConPTY gives proper terminal emulation — ANSI escapes, line editing, tab completion, Ctrl+C handling, window resize. The engine CLI relays between its own console and the PTY's I/O pipes, or relays non-console stdin (scriptable `sbx start`), and exits with the shell's exit code. On stop, the engine terminates every session's Job Object (which kills each shell and all its children).
- Trust boundary: this module's code runs in two contexts — engine CLI side (host user, unprivileged) handles runner launch and I/O relay; runner side (`sbx-user`) handles token creation, Job Object setup, and shell spawn. Same pattern as the elevation module.
- Depends on: winapi (process, pipe, ConPTY, Job Object, security-descriptor and environment APIs), tokens (called by the runner side), identity (reads credentials for `CreateProcessWithLogonW`), store (registers/deregisters PIDs).

### elevation

Role: run privileged operations via a UAC-elevated subprocess.

- Holds: `ShellExecuteEx` with `runas` verb to re-invoke the engine with an internal elevation subcommand, argument serialization, result communication via temp file, error propagation.
- Notes: each elevation is a separate UAC prompt. Launch the helper hidden (`SW_HIDE`) — no console window over the caller's terminal. UAC declined (`ERROR_CANCELLED`, 1223) raises `ElevationCancelled`. The elevated subprocess performs one operation (`install`, `create_mounts`, `repair_mounts`, `destroy_mounts`, `uninstall_cleanup`) and exits. No persistent elevated process.
- Depends on: winapi (`ShellExecuteEx`).

### proxy

Role: enforce per-sandbox network policy via TLS SNI inspection.

- Holds: async TCP server on loopback, CONNECT tunnel handling, TLS ClientHello parsing for SNI extraction, domain allowlist matching, sandbox identification via Job Object membership, policy table (Job Object → allowed domains | "all" | "none").
- Notes: Python asyncio. Runs as a separate long-lived process. Default policy is deny-all — a connection from an unknown process or one not in any registered Job Object is rejected. The allow/deny decision is made on the CONNECT target host. Engine communicates policy updates to the proxy over a local TCP socket; every control command carries a random secret the proxy generates at startup and writes to its PID file (host profile, unreadable to sandboxes) — without it, commands are rejected.
- PID→sandbox resolution: the proxy receives a connection, looks up the source PID via `GetExtendedTcpTable`, then checks which registered Job Object that PID belongs to (via `IsProcessInJob`). This handles the full process tree — the shell, its children (e.g. `claude`), and their children all inherit Job Object membership from the runner.
- Lifecycle: PID file + idle timeout. Proxy writes `%LOCALAPPDATA%\sbx\proxy.pid` (PID, proxy port, control port, control secret). On `sbx start`, engine checks if proxy is alive (PID file + process existence), starts it if not, registers the session's Job Object with the preset read from the config at that start. On session end or `sbx stop`, deregisters that session's (or every session's) Job Object. Proxy self-terminates after 60s with no registered sandboxes; `uninstall` stops it. Engine crash → proxy idles out. Proxy crash → WFP blocks everything (fail-safe), next start detects stale PID file and starts fresh.
- Depends on: winapi (`GetExtendedTcpTable`, `IsProcessInJob`).

### engine

Role: orchestration facade — the single API that CLI and TUI call.

- Holds: lifecycle commands (install, init, register, start, stop, unregister, uninstall, list, status), start reconciliation, session bookkeeping (add a session on start; `session_ended`: deregister it from the proxy, remove it, mark stopped when none are left; prune dead sessions), sequencing of sub-operations, error handling and rollback on partial failure.
- Notes: stateless between calls — all state lives in the store. Each command is a sequence of calls to core modules. Engine decides which operations need elevation and routes them through the elevation module.
- Elevation ordering: write store records only after the elevated step succeeds — a declined or failed register leaves nothing behind.
- Start sequence, split in two calls so a UI can show errors and the UAC overlay before handing over the terminal:
  - `prepare_start`: resolve the record (none → error pointing to `sbx register`); check install (`identity`); prune dead sessions. Not running → load config, refuse on a missing mount source or shell, `mounts.inspect`, one `repair_mounts` elevation if anything drifted. Running → mark `attaching`, skip repair, flag when the config's mounts differ from the metadata.
  - `run_session`: ensure the proxy, launch the session, register it, add it to the record.
- Depends on: config, store, identity, mounts, network, process, elevation.

### cli

Role: command-line interface — parses args and calls the engine.

- Holds: argument parsing (click or argparse), output formatting, exit codes.
- Notes: thin layer — no business logic. Maps 1:1 to engine commands. `sbx start` calls `prepare_start` then `run_session`. Owns the attach notice: when `attaching`, prints `sandbox already running. attaching to it..` to stderr and sleeps 1 s between the two calls. Bare `sbx` (no subcommand) launches the tui.
- Depends on: engine.

### tui

Role: fullscreen terminal UI — the screens in `specs/tui/spec.md`, on top of the engine.

- Holds: Textual app, screens (welcome, main, new-sandbox wizard, sandbox settings, tool-wide settings), key bindings.
- Notes: start = `prepare_start` with the TUI up (errors and UAC overlay visible), then `run_session` inside `App.suspend()`; resumes when the shell exits. Runs blocking engine calls (anything that may elevate) in a thread worker behind a "Waiting for admin approval…" overlay — the engine call blocks until UAC is answered. Owns its own attach notice (1 s overlay).
- Tests: Pilot (`run_test()`) for flows, `pytest-textual-snapshot` (SVG screenshot compare) for layout, both against a fake engine — no UAC, no real sandboxes.
- Depends on: engine.
- Must not depend on: any module below engine.

## Connections

```
                         ┌───────────┐   ┌───────────┐
                         │    cli    │   │    tui    │
                         └─────┬─────┘   └─────┬─────┘
                               │  ┌────────────┘
  ┌────────┐  ┌───────┐  ┌────▼──▼─┐
  │ config ◄──┤ store ◄──┤ engine  ├──────────────────┐
  └────────┘  └───▲───┘  └┬──┬──┬──┘                  │
                  │        │  │  │                     │
                  │ ┌──────▼┐ │ ┌▼───────┐ ┌──────────▼┐
                  │ │ident- │ │ │ network │ │ elevation │
                  │ │ ity   │ │ └──┬──────┘ └───────────┘
                  │ └───┬───┘ │    │
                  │     │     │    │    ┌───────┐
                  │     │     │    └────► proxy  │
                  │     │     │         └───┬───┘
                  │     │     │             │
                  │ ┌───▼─────▼──┐          │
                  └─┤  process   │          │
                    └──┬──────┬──┘          │
                       │      │             │
                    ┌──▼───┐  │             │
                    │tokens│  │             │
                    └──┬───┘  │             │
                       │      │             │
     ┌─────────────────▼──────▼─────────────▼──────────┐
     │                     winapi                       │
     └──────────────────────────────────────────────────┘
```

Hub: engine — every user-facing operation flows through it.

Entry points: cli, tui.

Universal leaves: winapi (all Win32 calls), config (pure parsing), store (pure persistence).

Internal edges:
- cli → engine : lifecycle commands
- engine → config : parse config for register/start (start re-reads it every time); scaffold config for init
- engine → store : read/write sandbox metadata
- engine → identity : install/uninstall user; install check; create SIDs
- engine → mounts : create/destroy bind links + ACLs on register/unregister; inspect/repair on start
- engine → network : install/uninstall WFP; start/stop proxy policy
- engine → process : start/stop shell processes
- engine → elevation : delegate privileged operations
- process → tokens : runner creates restricted token
- process → identity : read credentials for `CreateProcessWithLogonW`
- process → store : add/remove sessions (runner PID, Job Object name)
- network → proxy : start/stop proxy, register Job Object→policy
- identity → winapi, mounts → winapi, tokens → winapi, network → winapi, process → winapi, elevation → winapi, proxy → winapi

External edges:
- winapi → Windows kernel (syscalls via ntdll/win32)
- proxy → network (loopback TCP, forwarded TLS tunnels)
- elevation → Windows shell (UAC via `ShellExecuteEx`)

## Contracts

### cli → engine

```python
class Engine:
    def install() -> InstallResult
    def uninstall() -> None
    def init(project_path: Path) -> Path
        """Scaffold .sandbox/config.json. Returns the created path."""
    def register(project_path: Path = ".", config_path: Path | None = None,
               name: str | None = None) -> CreateResult
        """config_path defaults to <project_path>/.sandbox/config.json."""
    def unregister(sandbox: str) -> None       # name or project path
    def prepare_start(sandbox: str) -> PreparedStart   # name or project path; never registers
        """Checks; reconcile (may elevate) if not running. Raises on refusal. Launches nothing."""
    def run_session(prepared: PreparedStart,
                    size: tuple[int, int] | None = None) -> StartHandle
        """Open a new session in the prepared sandbox."""
    def stop(sandbox: str) -> None             # all sessions
    def list() -> list[SandboxInfo]
    def status(sandbox: str) -> SandboxStatus  # name or project path
    def session_ended(sandbox: str, session: str) -> None
        """That session's shell exited; stopped once no sessions remain."""
```

`PreparedStart` — frozen dataclass: the resolved record, `attaching: bool`, `mounts_differ: bool` (only meaningful when attaching).

`StartHandle` — opaque handle the CLI uses to relay I/O and wait for shell exit. Holds the session id (its nonce), the runner process handle and the relay streams.

`SandboxInfo` / `SandboxStatus` — frozen dataclasses. Status is a superset of info (adds, per session: runner PID + current Job Object members).

### engine → config

```python
class Mount:
    source: Path               # absolute, resolved at parse time
    target: str                # relative path under sandbox workspace

class SandboxConfig:
    """Frozen. All paths absolute. Validated at construction.
    Name is not part of the config — it's assigned at register time."""
    mounts: list[Mount]        # source (abs), target (relative); targets must be unique
    shell: ShellKind           # enum: git_bash, cmd, powershell, pwsh
    network: NetworkPreset     # enum: none, claude_api_only, all

def load_config(config_path: Path, project_root: Path | None = None) -> SandboxConfig
    """`.` in mounts resolves to project_root (default: the config's grandparent)."""

def scaffold_config(project_path: Path) -> Path
    """Write .sandbox/config.json with defaults. Raises ConfigError if it already exists.
    Returns the created file path."""
```

### engine → store

```python
class SandboxRecord:
    project_path: Path         # primary key — one sandbox per project
    name: str                  # display alias, default = project dir name
    state: SandboxState        # enum: registered, running, stopped
    synthetic_sid: str         # S-1-... string form
    config_path: Path          # usually <project>/.sandbox/config.json
    sessions: list[Session]    # live sessions; empty unless running
    created_at: datetime

class Session:
    id: str                    # the session's nonce
    runner_pid: int
    job_name: str              # Global\sbx-job-<name>-<nonce>

class Store:
    def get(project_path: Path) -> SandboxRecord | None
    def get_by_name(name: str) -> SandboxRecord | None
    def list() -> list[SandboxRecord]
    def add(record: SandboxRecord) -> None
    def update(project_path: Path, **fields) -> None
    def remove(project_path: Path) -> None
```

### engine → identity

```python
class Identity:
    def install_user() -> str
        """Create sbx-user and the sbx-users group, generate and store
        DPAPI-encrypted credentials. Return the username. Resets the
        password if the user already exists."""

    def uninstall_user() -> None
        """Delete sbx-user's profile, the account, the group, and stored credentials."""

    def grant_runner_access(user_sid: str) -> None
    def revoke_runner_access(user_sid: str) -> None
        """Read+execute for sbx-user on the Python installation and the sbx package."""

    def lock_system_dirs(group_sid: str) -> None
    def unlock_system_dirs(group_sid: str) -> None
        """Non-inherited deny create-file/create-folder for sbx-users on the
        system dirs Users/INTERACTIVE may write to."""

    def generate_sid() -> str
        """Create a random synthetic SID. Returns S-1-... string."""

    def is_installed() -> bool
        """sbx-user exists and its stored credentials are present."""

    def get_credentials() -> tuple[str, str]
        """Return (username, password) for sbx-user, decrypted from DPAPI store."""
```

### engine → mounts

```python
class MountSpec:
    source: Path               # absolute backing path
    target: str                # relative path under sandbox workspace
    sandbox_sid: str           # S-1-... SID to grant access

class Mounts:
    def create(sandbox_name: str, specs: list[MountSpec]) -> None
        """Create bind links; grant sandbox_sid and the sbx-users group on
        each source. Requires elevation and an installed group."""

    def destroy(sandbox_name: str) -> None
        """Remove bind links and the sandbox SID's ACEs; remove the group
        ACE unless another sandbox mounts the same source. Requires elevation."""

    def inspect(sandbox_name: str, specs: list[MountSpec]) -> MountRepair
        """Diff specs (from the config) against stored metadata; check ACEs and
        bind-link liveness. Unprivileged."""

    def repair(sandbox_name: str, repair: MountRepair) -> None
        """Apply a MountRepair; rewrite metadata. Requires elevation."""

    def differs(sandbox_name: str, specs: list[MountSpec]) -> bool
        """Config mounts differ from stored metadata (the attach warning). Unprivileged."""

class MountRepair:
    add: list[MountSpec]       # in config, not in metadata
    remove: list[MountSpec]    # in metadata, not in config
    regrant: list[MountSpec]   # source missing an ACE
    relink: list[MountSpec]    # bind link not live
    def empty() -> bool
```

### engine → network

```python
class Network:
    def install_wfp_rules(user_sid: str, proxy_port: int) -> None
        """Install static firewall rules scoped to sbx-user. Requires elevation."""

    def uninstall_wfp_rules() -> None
        """Remove WFP rules. Requires elevation."""

    def ensure_proxy_running() -> None
        """Start the proxy if not already alive."""

    def register_sandbox(job_handle: int, policy: NetworkPolicy) -> None
        """Register a session's Job Object and its network policy with the proxy."""

    def deregister_sandbox(job_handle: int) -> None
        """Deregister a session's Job Object from the proxy."""

    def stop_proxy() -> None
        """Stop the proxy if running; remove its PID file."""
```

### engine → elevation

```python
class ElevationHelper:
    def run_elevated(operation: str, args: dict) -> ElevationResult
```

Operations are string-tagged commands (`"install"`, `"create_mounts"`, `"repair_mounts"`, `"destroy_mounts"`, `"uninstall_cleanup"`). Args are JSON-serializable. The elevated subprocess deserializes, executes, and writes the result to a temp file. The helper reads the result and raises on error.

### process → tokens (runner-side)

```python
def create_sandbox_token(
    sandbox_sid: str,          # S-1-... string to convert back to SID
) -> int:                      # token HANDLE
```

Called inside the runner (running as `sbx-user`). Opens the runner's own process token, creates a restricted token with `DISABLE_MAX_PRIVILEGE` and `RestrictedSids = [sandbox_sid, BUILTIN\Users, Everyone, logon SID, account SID]`, and sets its object and default DACLs (see tokens). Returns the token handle for `CreateProcessAsUser`.

### network → proxy

```python
class ProxyControl:
    def __init__(control_port: int, secret: str)   # both from the PID file
    def start() -> None
    def stop() -> None
    def register(job_handle: int, policy: NetworkPolicy) -> None
    def deregister(job_handle: int) -> None

class NetworkPolicy:
    preset: NetworkPreset
    allowed_domains: list[str] | None   # None = use preset defaults
```

Engine communicates with the proxy over a local TCP socket on loopback. `ProxyControl` is the client stub in the engine; the proxy exposes a simple command protocol (register/deregister/stop/ping) on a separate control port from the HTTPS proxy port; commands without the proxy's secret are rejected.

## Cross-cutting

### Error policy

Raise exceptions for failures. Each module defines its own exception subclass inheriting from `SandboxError`. The engine catches and translates to user-facing messages. No silent fallbacks — if a bind link fails, the register operation fails loudly.

```python
class SandboxError(Exception): ...
class ConfigError(SandboxError): ...
class ElevationError(SandboxError): ...
class ElevationCancelled(ElevationError): ...   # user declined UAC; nothing changed
class MountError(SandboxError): ...
class TokenError(SandboxError): ...
class NetworkError(SandboxError): ...
class ProcessError(SandboxError): ...
class StoreError(SandboxError): ...
class IdentityError(SandboxError): ...
```

### Configuration

Two layers:
- Per-project: `.sandbox/config.json` — sandbox definition (mounts, shell, network).
- Global: `%LOCALAPPDATA%\sbx\` — store, credentials, mount metadata, proxy state (PID file incl. control secret). Not user-editable except through the CLI. Lives in the host profile, so sandboxes can't read it.

### Logging

Python `logging` module. Engine sets up a file handler to `%LOCALAPPDATA%\sbx\sbx.log` and a stderr handler for the CLI. Log level configurable via `--verbose` / `--debug` flags. The proxy logs to the same directory (`proxy.log`).

### Units

All paths are `pathlib.Path` objects internally. SIDs are strings (`S-1-...`) except at the winapi boundary where they're raw pointers. PIDs are `int`. Handles are `int` (raw Windows HANDLE values), always wrapped in a context manager or explicitly closed.

## Resolved decisions

- Proxy implementation — asyncio. The proxy only needs CONNECT tunneling + SNI peeking; mitmproxy is overkill.
- Proxy ↔ engine communication — local TCP socket. Python asyncio has clean TCP support; Windows named pipes are fiddly in Python.
- Store locking — file-level lock (`msvcrt.locking`).
- Process tree tracking — Job Objects, one per session. Runner creates a named Job Object (`Global\sbx-job-<sandbox-name>-<nonce>`), shell and all children inherit membership. Proxy opens the Job Object by name and calls `IsProcessInJob` to identify which sandbox a connecting process belongs to. Security descriptor on the Job Object grants SYSTEM and the host user only.
- Shell spawn API — `CreateProcessAsUser` with the restricted token, created suspended, assigned to the job, then resumed (no window where a child escapes the job).
- One token shape for all shells — git-bash no longer runs without RestrictedSids; the logon SID and account SID in RestrictedSids make Cygwin work (see tokens).
- Proxy port — fixed (47480), so the install-time firewall rule can name it. Control port stays dynamic, authenticated by a per-run secret.
- Environment — nothing inherited from the host; the shell gets `sbx-user`'s `CreateEnvironmentBlock` plus `HTTPS_PROXY`.
- Bind-link liveness — compare `os.stat` `(st_ino, st_dev)` of the virtual path and the source. Unprivileged: placeholder dirs inherit `Users` read. Bind links die on reboot (spike poc3, notes.md), so the first start after a reboot repairs every mount.
- Attach — `sbx start` on a running sandbox opens a new session, not a shared or taken-over one. Each session is independent; no multi-client relay.
- Attach notice — the engine has no UI, so `prepare_start` returns `attaching`; each frontend shows its own notice before `run_session`.
- Start split — `prepare_start` + `run_session`, not one call with a before-launch callback: the TUI must show errors and the UAC overlay before `App.suspend()`, and entering a context manager from a callback is awkward.
- TUI framework — Textual. Ready-made widgets for the sketched screens, headless flow tests (Pilot) and layout snapshot tests; `App.suspend()` hands the terminal to a session. Sacrificed: a heavier dependency than prompt_toolkit.
- Packaging — develop as a pip-installable package (`python -m sbx`), decide final packaging later. The process module holds the re-invocation command line in a single configurable point so swapping to a PyInstaller exe is a one-line change.

## Open decisions


- ConPTY window resize propagation — the engine CLI needs to detect its own console resize events and forward them to the pseudo-console via `ResizePseudoConsole`. Straightforward but needs testing across shell types.
