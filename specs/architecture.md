# Architecture — Windows Agent Sandbox

Status: draft. Source of truth for structure; the project spec (./spec.md) owns what the product does.

## Module overview

`Sbx.Engine` — class library, the engine; no UI:
- Engine — the facade the CLI and TUI call; sequences the other modules for each command.
- Config — scaffolds, loads, validates and resolves a sandbox's config file
- Profiles — the sandbox store, which is also the history: one entry file and one profile folder per sandbox; creates, links, checks, lists and deletes them.
- Shells — knows each shell kind: full name, executable, container command line, console attach mode.
- Bundle — knows sbx's install folder and the Git bundle in it; runs post-install.
- ListingDenies — computes the sibling denies that hide folders next to granted paths.
- Policy — turns a resolved config into a container spec: sbx's own description of a container (grants, denies, listing, network, command line), free of MXC types.
- SessionEnvironment — builds the container's environment block, including the config's `environment` with its host-side sources read.
- Proxy — one session's HTTP proxy; lets through only the preset's domains.
- Containers — the only module that talks to MXC: turns a container spec into an MXC request and spawns it.
- Terminal — connects a container to the host console: directly, or through ptybridge for git-bash.
- Sessions — tracks live sessions and stops them.
- Interop — thin Win32 wrappers (CsWin32) the other modules need.

`Sbx` — the executable, `sbx.exe`:
- Cli — the command line.
- Tui — the fullscreen UI.
- ContainerInit — container init: sbx as the container's first process; creates the AppContainer temp folder, then runs the shell.

Native:
- ptybridge — C helper in the container; runs bash on a Cygwin pseudo-terminal (git-bash).


## Principles

- Fail-safe — deny by default; the spec owns the defaults.
- No elevation — no process sbx runs is elevated, and sbx changes no ACLs or machine-wide settings (spec, Sandbox lifecycle).
- MXC behind one module — only Containers references `Microsoft.Mxc.Sdk`. Everything else uses sbx's own types. An SDK change touches one module.
- No abstraction without a second consumer — an interface exists where a test fake or a second implementation needs it (Containers, Sessions' clock and process probes), nowhere else.
- The container boundary is a trust boundary — everything arriving from inside a container (proxy traffic, terminal output, anything in the project folder) is untrusted input. sbx parses it defensively and never widens a session's policy from it.

Acid test: adding a shell touches Shells; changing a preset's domains touches Proxy; an MXC SDK update touches Containers; a new `environment` source touches Config and SessionEnvironment; a TUI screen touches Tui.

## Runtimes

| process | runs as / on | lives | constraint that forces it |
| --- | --- | --- | --- |
| session host — the sbx process that runs one session on its console (`sbx start`, or the TUI during a session); owns the session's proxy, console relay and stop event | host user, unprivileged; .NET 10 | as long as its session | containers end with their launcher (S8) and their console (S9); MXC pins a proxied container to the one proxy endpoint in its request, so the proxy sits in this process |
| other `sbx` commands (`list`, `stop`, `rm`, …) | host user, unprivileged | one command | — |
| container init (`sbx _container-init`) | inside the container (AppContainer) | as long as the shell | MXC creates the AppContainer's moniker inside the spawn call; only a process in the container can create its temp folder before the shell needs it (spec, Session start sequence) |
| shell and the user's tools | inside the container | until exit, or the session ends | — |
| `ptybridge.exe` (git-bash only) | inside the container, Cygwin runtime from the Git bundle | as long as bash | Cygwin programs on a Windows console hang in the container (S4) |

S1–S9: stages of the MXC feasibility experiment; findings in `mxc/experiment-feasibility/results.md`.

One running session = session host + container init + shell (+ `ptybridge.exe`) + the user's processes.

One binary, `sbx.exe` (self-contained single file; MXC's native DLLs beside it), hosts the CLI, the TUI and container init. `ptybridge.exe` is C, built in MSYS2. Both live in sbx's install folder with the Git bundle.

## Modules

Sixteen .NET modules — thirteen in the engine library (`Sbx.Engine`), three in the executable (`Sbx`) — plus the native ptybridge.

Summarised in Module overview; one card each below.

### Interop

Role: Win32 access the engine needs beyond .NET's own APIs.

- Holds: CsWin32-generated P/Invoke (`NativeMethods.txt`) and thin safe wrappers: console modes and code pages, `CreateEnvironmentBlock` for the current user, junction creation/inspection/removal (reparse points), hardlink creation and file identity (`GetFileInformationByHandle`), named events, process start time and termination, `SetConsoleCtrlHandler`.
- Notes: wrappers return .NET types and throw `Win32Exception`; no sandbox concepts.
- Depends on: nothing.

### Config

Role: load, validate and resolve a sandbox's config file; scaffold a new one.

- Holds: JSON parsing (`System.Text.Json`), path resolution (`.` → project folder, `~` → host profile), mounts (`source`, `mode`, optional `@profile/` target), shell kind, network preset, `environment` entries (string or host source), defaults (`mode` `ro`, shell `git-bash`, network `none`), duplicate checks, the scaffold `sbx init` writes.
- Notes: returns an immutable `SandboxConfig` plus warnings (e.g. a `target` not under `@profile/`). Paths resolved to absolute at parse time. Unknown keys ignored. Doesn't touch the filesystem beyond reading the file and checking mount sources exist; doesn't read `environment` sources.
- Depends on: Shells (kind names).

### Profiles

Role: the sandbox store — one entry file and one profile folder per sandbox (spec, History; spec, Sandbox profile).

- Holds: sandbox id (short hash of normalized project folder + config path); entry files `p\<id>.json` (project folder, config path, last start) — create, touch, list, collision check; profile folders `p\<id>\` with the standard profile folders; profile links for `@profile/` mounts (junction for a folder, hardlink for a file; same-volume check); link check and re-creation at start; size; deletion — profile first, links removed without following them, entry last, so a locked file keeps the entry; orphan scan (profile folders without an entry file).
- Notes: no lock — one sandbox always gets the same id, so racing first starts create the same folder and entry. Entry writes go to a temp file, then rename. A link's identity check is the file ID of link and source (hardlink) or the reparse target (junction).
- Depends on: Interop.

### Shells

Role: know each shell kind.

- Holds: kinds and full names (spec, Shell), executable lookup on the host, the container command line per kind (git-bash: `ptybridge.exe` + the bundle's `usr\bin\bash.exe --login`; others: the executable), attach mode per kind (Terminal's inherit or VT relay mode), shell-specific environment (`CHERE_INVOKING` for git-bash).
- Depends on: Bundle.

### Bundle

Role: know sbx's install folder and the Git bundle in it.

- Holds: install folder (the folder of `sbx.exe`), Git bundle paths (`usr\bin\bash.exe`, `ptybridge.exe`), provenance file, running `post-install.bat` at install, the install marker (`%LOCALAPPDATA%\sbx\installed.json`).
- Depends on: nothing.

### ListingDenies

Role: compute the sibling denies that narrow folder listing.

- Holds: given the grant list, every subfolder of each ancestor of a grant that isn't itself an ancestor or a grant; skips junctions, the read-only default trees and `C:\ProgramData` (spec, Container request).
- Notes: pure function over a filesystem view (interface for tests: enumerate subfolders, is-junction). Runs at every start.
- Depends on: nothing.

### Policy

Role: turn a resolved config into a container spec.

- Holds: grants (mounts, sandbox profile rw, `.sandbox\` ro, read-only defaults, install folder ro), listing (`C:\` + ListingDenies' result), network (none / proxy at a port / all), UI enabled, working directory, the container init command line wrapping the shell's.
- Notes: also answers "is this path readable in the container" for SessionEnvironment's `PATH` filter. No MXC types.
- Depends on: Config, ListingDenies, Shells, Bundle.

### SessionEnvironment

Role: build the container's environment block (spec, Session environment).

- Holds: the fresh logon block (Interop `CreateEnvironmentBlock`), profile variables, filtered `PATH`, system `PSModulePath`, proxy variables, Claude Code variables, shell variables; the config's `environment` — strings as is, `file` sources read and trimmed, `env` sources from the session host's environment, a missing or empty source refused with the var and source named.
- Notes: values read from sources live only in memory and the container's environment block; never logged, never written.
- Depends on: Interop, Policy (readability), Shells.

### Proxy

Role: one session's HTTP proxy for proxied presets.

- Holds: loopback listener on a free port, `CONNECT` tunnelling with SNI read from the ClientHello, plain-HTTP absolute-form `GET` forwarding, the preset's lists (Anthropic domains incl. `platform.claude.com` for `CONNECT`; certificate-authority hosts for plain `GET`), refusal of everything else, per-session decision log.
- Notes: async sockets (`System.Net.Sockets`), no TLS interception, no control channel, no PID lookup: the session host creates it with one policy and disposes it with the session. Ports the decision logic of `sbx/proxy.py`.
- Depends on: nothing.

### Containers

Role: everything MXC — the only module that references `Microsoft.Mxc.Sdk`.

- Holds: container spec → `ContainerRequest` (`FilesystemPolicy`, `ProcessContainer` containment with `EnumeratePaths`, `UiPolicy`, `NetworkPolicy` incl. the ingress settings proxied presets need, `InheritDefaultEnvironment = false` + the built environment, no timeout); tier check (`BaseContainer` only, via `Probe`); spawn with inherited stdio or with pipes; platform support (`MxcPlatform`).
- Notes: exposes `IContainerLauncher` / `IContainerProcess` so the rest is testable without MXC.
- Depends on: nothing in sbx (MXC SDK only).

### Terminal

Role: connect a session's container to the host console.

- Holds: inherit mode (spawn with inherited stdio, wait); VT relay mode — the session host relays between the host console and `ptybridge.exe` in the container, for git-bash (host console to raw VT and UTF-8, input and output pumps, resize forwarded in-band as `ESC ] 777 ; rows ; cols BEL`, console modes restored on exit); non-console stdin passed through.
- Notes: from the spike launcher's `PtyBridgeSession`/`ConsoleModes`, with its two fixes kept: take the container's streams before waiting on it; leave `CONIN$`/`CONOUT$` open after restoring modes (closing under a pending read blocks). Session host ignores Ctrl+C itself; the shell gets it.
- Depends on: Containers, Interop.

### Sessions

Role: track live sessions and stop them.

- Holds: session records under `%LOCALAPPDATA%\sbx\sessions\<session id>.json` (sandbox id, session-host PID and start time, container PID, proxy port, stop event name); a named stop event per session (`Local\sbx-stop-<session id>`); liveness (process exists with the recorded start time — PID reuse safe); pruning of dead records; stop: set the event, wait up to 5 s, then terminate the session host.
- Notes: the session host waits on its stop event alongside the shell; on signal it kills its container, restores the console, removes its record, exits.
- Depends on: Interop.

### Engine

Role: the facade CLI and TUI call; sequences the core modules.

- Holds: install, init, start (split: `PrepareStart` → `RunSession`), stop, status, list, remove, remove all, uninstall; start checks; first-start creation (entry + profile); orphan reporting.
- Notes: stateless between calls — state lives in Profiles and Sessions. The start split lets the TUI show refusals before it hands over the terminal.
- Depends on: Config, Profiles, Shells, Bundle, Policy, SessionEnvironment, Proxy, Containers, Terminal, Sessions.

### Cli

Role: command-line interface.

- Holds: argument parsing, output and exit codes; one-line errors; the "starting another session" notice; bare `sbx` opens the TUI.
- Notes: never prints a stack trace (spec, CLI).
- Depends on: Engine.

### Tui

Role: the fullscreen UI in `specs/tui/spec.md`.

- Holds: Terminal.Gui v2 app, screens, key bindings, the hand-over of the terminal to a session and back.
- Notes: long engine calls run via `Task.Run` behind a progress view. While a session runs, the TUI process is its session host.
- Depends on: Engine.
- Must not depend on: any module below Engine.

### ContainerInit

Role: container init (see Module overview).

- Holds: ignore Ctrl+C for itself; create the folder `GetTempPath` returns; start the shell command line on the same console with inherited handles; wait; exit with the shell's exit code.
- Notes: dispatched first thing in `Main` (`sbx _container-init -- <command line>`), before any engine or MXC initialization — fast start, and nothing that needs the temp folder. Hidden from help.
- Depends on: Interop.
- Must not depend on: Engine, Containers.

### ptybridge

Role: run bash on a Cygwin pseudo-terminal inside the container (git-bash).

- Holds: `forkpty` for the given program; stdin ↔ master relay; in-band resize (`ESC ] 777 ; rows ; cols BEL` → `TIOCSWINSZ`); child-exit watch (SIGCHLD + 200 ms poll), 300 ms drain; returns the child's exit code.
- Notes: C, built in MSYS2 against the patched runtime; shipped in the Git bundle (`usr\bin`). From `poc/mxc-feasibility/ptybridge`.
- Depends on: Git bundle's runtime.

## Connections

Internal edges:
- Cli → Engine : Engine API
- Tui → Engine : Engine API
- Engine → Config : `ConfigLoader.Load`, `ConfigLoader.Scaffold`
- Engine → Profiles : `ProfileStore`
- Engine → Bundle : `InstallLayout`
- Engine → Policy : `PolicyBuilder.Build`
- Engine → SessionEnvironment : `EnvironmentBuilder.Resolve`, `EnvironmentBuilder.Build`
- Engine → Proxy : `SessionProxy.Start`
- Engine → Terminal : `TerminalAttach.Run`
- Engine → Sessions : `SessionRegistry`
- Engine → Containers : `ContainerPlatform.Check`
- Policy → ListingDenies : `ListingDenies.Compute`
- Policy → Shells, Bundle; SessionEnvironment → Shells, Policy (readability)
- Terminal → Containers : `IContainerLauncher`
- Interop ← Profiles, SessionEnvironment, Terminal, Sessions, ContainerInit

External edges:
- Containers → MXC (`Microsoft.Mxc.Sdk`, native `mxc_ffi.dll`) → Windows PSEC
- Proxy → the network (allowed hosts only)
- Bundle → `post-install.bat` (host, at install)
- Container → ContainerInit → shell (→ ptybridge → bash)

Solid arrows: code dependencies (caller → callee). Dotted: runtime links across the container boundary.

```mermaid
flowchart TD
    subgraph entry["Entry points — sbx.exe, host side"]
        Cli
        Tui
    end

    Engine{{Engine}}

    subgraph core["Core — Sbx.Engine"]
        SessionEnvironment
        Policy
        Config
        Profiles
        Sessions
        Terminal
        Proxy
        ListingDenies
        Shells
        Bundle
        Containers
        Interop
    end

    subgraph inside["Inside the container"]
        ContainerInit["ContainerInit — sbx.exe"]
        ptybridge["ptybridge — C"]
    end

    MXC[("MXC SDK")]
    Net(("network"))

    Cli --> Engine
    Tui --> Engine
    Engine --> Config & Profiles & Sessions & Policy & SessionEnvironment & Proxy & Terminal & Containers & Shells & Bundle
    SessionEnvironment --> Policy & Shells & Interop
    Policy --> Config & ListingDenies & Shells & Bundle
    Config --> Shells
    Shells --> Bundle
    Terminal --> Containers & Interop
    Profiles --> Interop
    Sessions --> Interop
    ContainerInit --> Interop
    Containers --> MXC
    Proxy --> Net

    Containers -.->|spawns| ContainerInit
    ContainerInit -.->|"runs (git-bash)"| ptybridge
    Terminal -.->|VT relay| ptybridge
```

Hub: Engine. Entry points: Cli, Tui, ContainerInit. Universal leaves: Interop; the data folder `%LOCALAPPDATA%\sbx` (Profiles, Sessions, logs).

## Contracts

Shared types (`Sbx.Engine`):

```csharp
public sealed record SandboxRef(string ProjectFolder, string? ConfigPath);   // ConfigPath null = <folder>\.sandbox\config.json
public enum MountMode { ReadOnly, ReadWrite }
public sealed record Mount(string Source, MountMode Mode, string? ProfileTarget); // ProfileTarget relative to the profile
public enum ShellKind { GitBash, Cmd, PowerShell, Pwsh }
public enum NetworkPreset { None, ClaudeApiOnly, All }
public abstract record EnvValue { public sealed record Literal(string Value) : EnvValue;
    public sealed record File(string Path) : EnvValue; public sealed record Env(string Name) : EnvValue; }
public sealed record SandboxConfig(string ProjectFolder, string ConfigPath, IReadOnlyList<Mount> Mounts,
    ShellKind Shell, NetworkPreset Network, IReadOnlyDictionary<string, EnvValue> Environment);
public abstract record SandboxState { public sealed record Running(int Sessions) : SandboxState;
    public sealed record Stopped : SandboxState; public sealed record FolderMissing : SandboxState; }
```

### Cli / Tui → Engine

```csharp
public sealed class Engine
{
    void Install();                                              // throws NotSupportedHost, …
    string Init(string projectFolder);                           // path of the written config
    StartPlan PrepareStart(SandboxRef sandbox);                  // start checks; throws StartRefused
    int RunSession(StartPlan plan, CancellationToken stop);      // blocks until the shell exits; returns its code
    StopResult Stop(SandboxRef sandbox);
    SandboxStatus Status(SandboxRef sandbox);
    IReadOnlyList<SandboxListing> List();                        // history + orphan profiles
    RemoveReport Remove(SandboxRef sandbox);                     // what it deleted; partial on locked files
    RemoveReport RemoveAll();
    UninstallReport Uninstall();                                 // includes the install folder to print
}
public sealed record StartPlan(SandboxConfig Config, SandboxEntry Sandbox, ResolvedEnvironment Environment,
    bool AnotherSessionRunning, IReadOnlyList<string> Warnings);
public sealed record SandboxListing(SandboxRef Sandbox, SandboxState State, DateTimeOffset? LastStart, bool Orphan);
```

- `StartPlan` can only come from `PrepareStart`: `RunSession` never sees an unchecked config or an unread source.
- `RunSession` runs on the caller's console; the TUI calls it after handing over the terminal.

### Engine → Config

```csharp
public static class ConfigLoader
{
    static LoadResult Load(SandboxRef sandbox);                  // throws ConfigException naming key or mount
    static string Scaffold(string projectFolder);                // refuses an existing file
}
public sealed record LoadResult(SandboxConfig Config, IReadOnlyList<string> Warnings);
```

### Engine → Profiles, Sessions

```csharp
public sealed class ProfileStore
{
    SandboxEntry Ensure(SandboxRef s);          // first start: entry + profile; throws ProfileException on an id collision
    SandboxEntry? Find(SandboxRef s);
    IReadOnlyList<SandboxEntry> All();
    IReadOnlyList<string> Orphans();             // profile folders without an entry file
    void Touch(string id);                       // last start
    void EnsureLinks(SandboxEntry e, IEnumerable<Mount> m);
    DeleteReport Delete(string id);              // profile, then entry; a locked file keeps the entry
    long Size(string id);
}
public sealed record SandboxEntry(string Id, string ProjectFolder, string ConfigPath, DateTimeOffset? LastStart, ProfilePaths Profile);
public sealed record ProfilePaths(string Root, string AppData, string LocalAppData, string Temp, string ClaudeConfig);

public sealed class SessionRegistry { SessionHandle Register(string sandboxId, uint containerPid, ushort? proxyPort);
    IReadOnlyList<SessionInfo> Live(string sandboxId); StopResult StopAll(string sandboxId, TimeSpan grace); }
public sealed class SessionHandle : IDisposable { WaitHandle StopRequested { get; } }   // Dispose removes the record
```

### Engine → Policy, SessionEnvironment

```csharp
public static class PolicyBuilder { ContainerSpec Build(SandboxConfig c, ProfilePaths p, InstallLayout install, ushort? proxyPort); }
public sealed record ContainerSpec(IReadOnlyList<string> ReadOnly, IReadOnlyList<string> ReadWrite,
    IReadOnlyList<string> Denied, IReadOnlyList<string> Enumerate, NetworkSpec Network, string WorkingDirectory,
    string CommandLine, IReadOnlyDictionary<string, string> Environment)
{ bool IsReadable(string path); }
public abstract record NetworkSpec { public sealed record None : NetworkSpec;
    public sealed record ViaProxy(ushort Port) : NetworkSpec; public sealed record All : NetworkSpec; }

public static class EnvironmentBuilder
{
    static ResolvedEnvironment Resolve(SandboxConfig c);   // reads sources; throws StartRefused naming var and source
    static IReadOnlyDictionary<string, string> Build(ResolvedEnvironment env, ProfilePaths p, ContainerSpec spec, ushort? proxyPort);
}
public sealed class ResolvedEnvironment { }               // the config's `environment` with sources read; ToString() names vars only
```

- `Resolve` runs in `PrepareStart` (a start check); `Build` in `RunSession`.
- Policy builds the spec without environment; Engine adds the environment (`spec with { Environment = … }`) — `IsReadable` is needed first.

### Engine → Proxy

```csharp
public sealed class SessionProxy : IAsyncDisposable
{
    static Task<SessionProxy> StartAsync(NetworkPreset preset, ILogger log, CancellationToken ct);   // only for ClaudeApiOnly
    ushort Port { get; }
}
```

### Engine → Terminal → Containers

```csharp
public static class TerminalAttach { int Run(IContainerLauncher launcher, ContainerSpec spec, AttachMode mode, WaitHandle stop); }
public enum AttachMode { Inherit, VtRelay }

public interface IContainerLauncher { IContainerProcess Spawn(ContainerSpec spec, Stdio stdio); }   // Stdio: Inherit | Pipes
public interface IContainerProcess : IDisposable { uint Id { get; } Stream? Input { get; } Stream? Output { get; }
    Stream? Error { get; } Task<int> WaitAsync(CancellationToken ct); void Kill(); }
public static class ContainerPlatform { void Check(); }   // throws NotSupportedHost naming the requirement
```

- `Spawn` refuses any tier but `BaseContainer`.
- `TerminalAttach.Run` kills the container when `stop` is signalled and always restores the console.

### ContainerInit

Command line: `sbx.exe _container-init -- <shell command line>`. Exit code: the shell's; 125 for its own failure (message on stderr). Contract with the shell: same console, same environment, working directory unchanged.

### Terminal ↔ ptybridge

Byte stream over the container's stdin/stdout pipes: raw VT both ways; host → bridge resize as `ESC ] 777 ; <rows> ; <cols> BEL`, stripped by the bridge. Bridge exit code = bash's.

## Cross-cutting

### Error policy

Exceptions for failures; no silent fallbacks. Each module throws its own subclass of `SbxException`, which carries a one-line user message:

```csharp
public class SbxException(string message) : Exception(message);
public sealed class ConfigException(string message) : SbxException(message);
public sealed class StartRefused(string message) : SbxException(message);     // any start check
public sealed class NotSupportedHost(string message) : SbxException(message);
public sealed class ProfileException(string message) : SbxException(message);
public sealed class ContainerException(string message) : SbxException(message);
```

Cli prints `error: <message>` and exits 1; any other exception: one line naming the log file, exit 1, stack trace only in the log. Tui shows the same message in a dialog.

### Configuration

- Per sandbox: the config file (spec, Configuration).
- Global data: `%LOCALAPPDATA%\sbx\` — `installed.json`, `p\` (profiles and their entry files), `sessions\` (records), `logs\`. Not user-editable except through sbx. Outside every grant.
- Install folder: wherever the zip was unpacked; found from `sbx.exe`'s own path.

### Logging

`Microsoft.Extensions.Logging` with a file provider: `%LOCALAPPDATA%\sbx\logs\sbx.log` for commands, `logs\session-<id>.log` per session (start sequence, container spec summary, proxy decisions, stop). `--verbose` adds stderr output. Environment values are never logged, only names.

### Async and threading

- Async with `CancellationToken` at I/O: proxy, VT relay pumps, container wait.
- Engine API is synchronous at the top (`RunSession` blocks for the session); the TUI calls long operations through `Task.Run`.

### Units

- Paths: absolute, `Path.GetFullPath`-normalized strings; compared `OrdinalIgnoreCase`.
- PIDs `uint` (MXC's type); ports `ushort`; times `DateTimeOffset` UTC.
- Windows handles: `SafeHandle` subclasses from CsWin32, disposed deterministically.

### Testing

- Unit: xUnit, `Sbx.Engine.Tests` and `Sbx.Tests`. Fakes for `IContainerLauncher` and ListingDenies' filesystem view; no MXC in unit tests.
- System: Python, `tests/system`, black-box against the installed tool (spec, Tech stack).

## Resolved decisions

- One executable — `sbx.exe` hosts CLI, TUI and container init; engine is a class library. Optimised for: one thing to ship and version. Sacrificed: CLI start-up carries the TUI's dependencies.
- Container init is sbx itself (`_container-init`). Optimised for: no extra binary. Sacrificed: .NET start-up per session (not measured), and a packaging rule — native libraries beside the exe, never unpacked to temp. Rejected: creating the folder from outside (races the shell), a PowerShell one-liner (+0.3–1 s), a separate native helper (one more binary).
- Proxy per session, in the session host (spec, Network isolation). Rejected: shared background proxy — needs a control channel and policy registration, and one fault reaches every sandbox.
- Stop by signal, then kill — named stop event, 5 s grace, then terminate the session host. Optimised for: the host console is restored (a killed git-bash session would leave it in raw VT mode). Sacrificed: a record + event per session.
- Win32 via CsWin32. Standard generator; typed structs and `SafeHandle`s.
- MXC confined to Containers behind a neutral container spec — the SDK is young (1.x, changes per release).
- History as one entry file per sandbox beside its profile, id hashed from folder + config path. Optimised for: no lock, no second store to drift from the profile folders. Sacrificed: `sbx list` reads one file per sandbox.
- `environment` sources read in SessionEnvironment, not a module of their own — it's their only consumer.

## Open decisions

- Terminal.Gui v2 hand-over: the API for releasing the terminal to a session and taking it back (Textual's `App.suspend()` equivalent) — verify against v2.
- TUI tests: Terminal.Gui v2's headless driver and any snapshot support — verify before writing `tests.md`.
- CLI argument parsing: `System.CommandLine` (check its release state for .NET 10) or a small hand parser.
- PSReadLine history: S2 turned history saving off because it wrote to the host profile; with `USERPROFILE` and `APPDATA` pointing at the sandbox profile it may just work there — check, then drop the workaround if so.
- Container init start-up time inside a container — measure; if large, revisit the separate helper.
- Session log retention.
