# Architecture — Windows Agent Sandbox

Status: approved. Source of truth for structure; the project spec (./spec.md) owns what the product does.

## Module overview

`Sbx` — the executable, `sbx.exe`: self-contained single file, in sbx's install folder:
  - contains both CLI and TUI - we didn't want multiple binaries for these.
- CLI — the command line.
- TUI — the fullscreen UI.
- ContainerInit — container init: sbx command that runs as the container's first process; creates the AppContainer temp folder, then runs the shell.

`Sbx.Engine` — class library, the engine; no UI:
- Bundle — knows sbx's install folder and the Git bundle in it; runs post-install.
- Engine — the facade the CLI and TUI call; sequences the other modules for each command.
- Config — scaffolds, loads, validates and resolves a sandbox's config file
- Profiles — the sandbox store, which is also the history: one entry file and one profile folder per sandbox; creates, links, checks, lists and deletes them.
- Sessions — tracks live sessions and stops them.
- Proxy — one session's HTTP proxy; lets through only the preset's domains.
- ContainerLauncher — the only module that talks to MXC: turns a container spec into an MXC request and spawns it.
- Shells — knows each shell kind: full name, executable, container command line, console attach mode.
- ListingDenies — computes the sibling denies that hide folders next to granted paths.
- ContainerSpecBuilder — turns a resolved config into a container spec: sbx's own description of a container (grants, denies, listing, network, command line), free of MXC types.
- SessionEnvironment — builds the container's environment block, including the config's `environment` with its host-side sources read.
- SessionRunner — runs one session's container on the host console: spawns it, connects it (directly, or through ptybridge for git-bash), waits, kills it on stop. Runs in the session host: the sbx process that runs the session — `sbx start`, or the TUI during a session.
- Interop — thin Win32 wrappers (CsWin32) the other modules need.

Native, in the Git bundle:
- ptybridge — C helper in the container; runs bash on a Cygwin pseudo-terminal (git-bash).

Dependencies — an arrow means "uses". The thick arrow: Engine uses every module in the box. Blue: in `sbx.exe`; yellow: native. Dotted: a runtime link inside the container, not a code dependency.

```mermaid
flowchart TB
    CLI --> Engine
    TUI --> Engine
    Engine ==> used

    subgraph used["used directly by Engine"]
        SessionEnvironment --> ContainerSpecBuilder
        SessionEnvironment --> Shells
        ContainerSpecBuilder --> Config
        ContainerSpecBuilder --> Shells
        ContainerSpecBuilder --> Bundle
        Config --> Shells
        Shells --> Bundle
        SessionRunner --> ContainerLauncher["ContainerLauncher<br/>wraps the MXC SDK"]
        Profiles
        Sessions
        Proxy
    end

    ContainerSpecBuilder --> ListingDenies
    SessionEnvironment --> Interop
    SessionRunner --> Interop
    Profiles --> Interop
    Sessions --> Interop
    ContainerInit --> Interop
    ContainerInit -.->|runs, git-bash| ptybridge

    classDef exe fill:#dbeafe,stroke:#1e40af,color:#111
    classDef core fill:#f3f4f6,stroke:#4b5563,color:#111
    classDef native fill:#fef3c7,stroke:#92400e,color:#111
    class CLI,TUI,ContainerInit exe
    class ptybridge native
    class Engine,Config,Profiles,Sessions,Proxy,SessionRunner,ContainerSpecBuilder,SessionEnvironment,Shells,Bundle,ContainerLauncher,ListingDenies,Interop core
    style used fill:#fafafa,stroke:#9ca3af
```

Hub: Engine. Entry points: CLI, TUI, ContainerInit. Universal leaves: Interop; the data folder `%LOCALAPPDATA%\sbx-data` (Profiles, Sessions, logs).

## Principles

- Fail-safe — deny by default; the spec owns the defaults.
- No elevation — no process sbx runs is elevated.
- MXC behind one module — only ContainerLauncher references `Microsoft.Mxc.Sdk`. An SDK change touches one module.
- The container boundary is a trust boundary — everything arriving from inside a container (proxy traffic, terminal output, anything in the project folder) is untrusted input. sbx parses it defensively and never widens a session's policy from it.

## Modules

Continuation from Module overview.

### Bundle

Role: know sbx's install folder and the Git bundle in it.

- Holds: install folder (the folder of `sbx.exe`), Git bundle paths (`usr\bin\bash.exe`, `ptybridge.exe`), the `shims` folder (`claude` for git-bash — spec, Claude Code status line), provenance file, running `post-install.bat` at install, the install marker (`%LOCALAPPDATA%\sbx-data\installed.json`).
- Depends on: nothing.

### Engine

Role: the facade CLI and TUI call; sequences the core modules.

- Holds: install, init, start (split: `PrepareStart` → `RunSession`), stop, status, list, remove, remove all, uninstall; start checks; first-start creation (entry + profile); the session folder's order in `RunSession` — create after registering, prune, delete after the container is gone (spec, Session folder); orphan reporting.
- Notes: stateless between calls — state lives in Profiles and Sessions. The start split lets the TUI show refusals before it hands over the terminal.
- Depends on: Config, Profiles, Shells, Bundle, ContainerSpecBuilder, SessionEnvironment, Proxy, ContainerLauncher, SessionRunner, Sessions.

### Config

Role: load, validate and resolve a sandbox's config file and the user settings file; scaffold a new config.

- Holds: JSON parsing (`System.Text.Json`); an editable `ConfigDocument` over the JSON tree (`JsonNode`) — change shell, network, command, mounts, environment; save with 2-space indent, unknown keys kept; path resolution (`.` → project folder, `~` → host profile), mounts (`source`, `mode`, optional `@profile/` or `@session/` target), sandbox aliases in `environment` strings (spec, Environment variables) — parsed to an alias value (kind + relative path), expanded by SessionEnvironment, shell kind, network preset, launch command, `environment` entries (string or host source), defaults (`mode` `ro`, shell `git-bash`, network `none`, no command), duplicate checks, the scaffold `sbx init` writes; user settings (spec, User settings) — `UserSettings.Load` over `settings.json` in the data folder, an editable `SettingsDocument` saved the same way as `ConfigDocument`.
- Notes: returns an immutable `SandboxConfig` plus warnings (e.g. a `target` under neither alias). Paths resolved to absolute at parse time. Unknown keys ignored. Doesn't touch the filesystem beyond reading the file and checking mount sources exist; doesn't read `environment` sources.
- Depends on: Shells (kind names).

### Profiles

Role: the sandbox store — one entry file and one profile folder per sandbox (spec, History; spec, Sandbox profile).

- Holds: sandbox id (short hash of normalized project folder + config path); entry files `p\<id>.json` (project folder, config path, last start) — create, touch, list, collision check; profile folders `p\<id>\` with the standard profile folders; profile links for `@profile/` mounts (junction for a folder, hardlink for a file; same-volume check); link check and re-creation at start; session folders `p\<id>\s\<session id>\` (spec, Session folder) — create with their `@session/` links, delete without following links, prune those whose session isn't live (liveness asked of Sessions through a callback, so Profiles doesn't depend on Sessions); size; deletion — profile first, links removed without following them, entry last, so a locked file keeps the entry; orphan scan (profile folders without an entry file); sandbox names (spec, Sandbox name) over a set of sandboxes; the Claude settings file in the profile — the status line tag composed with the user's own `statusLine`, read from Claude's `settings.json`, never written (spec, Claude Code status line).
- Notes: no lock — one sandbox always gets the same id, so racing first starts create the same folder and entry. Entry writes go to a temp file, then rename. A link's identity check is the file ID of link and source (hardlink) or the reparse target (junction).
- Depends on: Interop.

### Sessions

Role: track live sessions and stop them.

- Holds: session records under `%LOCALAPPDATA%\sbx-data\sessions\<session id>.json` (sandbox id, session-host PID and start time, container PID, proxy port, stop event name); a named stop event per session (`Local\sbx-stop-<session id>`); liveness (process exists with the recorded start time — PID reuse safe); pruning of dead records; stop: set the event, wait up to 5 s, then terminate the session host.
- Notes: the session host waits on its stop event alongside the shell; on signal it kills its container, restores the console, deletes its session folder, removes its record, exits. Clock and process probes sit behind interfaces, for tests.
- Depends on: Interop.

### Proxy

Role: one session's HTTP proxy for proxied presets.

- Holds: loopback listener on a free port; `CONNECT` tunnelling — port 443, names only, ClientHello read before the upstream connect, SNI must equal the `CONNECT` host; plain-HTTP absolute-form `GET` forwarding — port 80, `Host` must match the URI; upstream addresses public only (spec, Network isolation); the preset's lists (Anthropic domains incl. `platform.claude.com` for `CONNECT`; certificate-authority hosts for plain `GET`), refusal of everything else, per-session decision log.
- Runs in: the session host, one per session — MXC pins a proxied container to the one proxy endpoint in its request.
- Notes: async sockets (`System.Net.Sockets`), no TLS interception, no control channel, no PID lookup: created with one policy, disposed with the session. Ports the decision logic of `sbx/proxy.py`.
- Depends on: nothing.

### ContainerLauncher

Role: everything MXC — the only module that references `Microsoft.Mxc.Sdk`.

- Holds: container spec → `ContainerRequest` (`FilesystemPolicy`, `ProcessContainer` containment with `EnumeratePaths`, `UiPolicy`, `NetworkPolicy` incl. the ingress settings proxied presets need, `InheritDefaultEnvironment = false` + the built environment, no timeout); tier check (`BaseContainer` only, via `Probe`); spawn with inherited stdio or with pipes; platform support (`MxcPlatform`).
- Notes: exposes `IContainerLauncher` / `IContainerProcess` so the rest is testable without MXC.
- Depends on: nothing in sbx (MXC SDK only).

### Shells

Role: know each shell kind.

- Holds: kinds and full names (spec, Shell), executable lookup on the host, the container command line per kind (git-bash: `ptybridge.exe` + the bundle's `usr\bin\bash.exe --login`; powershell, pwsh: the executable + `-NoExit -EncodedCommand` with the prompt wrapper; cmd: the executable, plus `/K` with the `claude` doskey macro when the Claude settings file was written and the launch command, verbatim, when one applies; the powershell script also defines the `claude` function and runs `SBX_COMMAND`; bash's `PROMPT_COMMAND` runs it too — spec, Launch command technical design), attach mode per kind (SessionRunner's inherit or VT relay mode), shell-specific environment (`CHERE_INVOKING` for git-bash; prompt variables — spec, Shell prompt).
- Depends on: Bundle.

### ListingDenies

Role: compute the sibling denies that narrow folder listing.

- Holds: given the grant list, every subfolder of each ancestor of a grant that isn't itself an ancestor or a grant; skips junctions, the read-only default trees and `C:\ProgramData` (spec, Container request).
- Notes: pure function over a filesystem view (interface for tests: enumerate subfolders, is-junction). Runs at every start.
- Depends on: nothing.

### ContainerSpecBuilder

Role: turn a resolved config into a container spec.

- Holds: grants (mounts, sandbox profile rw, `.sbx\` ro, read-only defaults, install folder ro), listing (`C:\` + ListingDenies' result), network (none / proxy at a port / all), UI enabled, working directory, the container init command line wrapping the shell's.
- Notes: also answers "is this path readable in the container" for SessionEnvironment's `PATH` filter. No MXC types.
- Depends on: Config, ListingDenies, Shells, Bundle.

### SessionEnvironment

Role: build the container's environment block (spec, Session environment).

- Holds: the fresh logon block (Interop `CreateEnvironmentBlock`), profile variables, filtered `PATH` (git-bash: the install's `shims` first), system `PSModulePath`, proxy variables, Claude Code variables (`SBX_CLAUDE_SETTINGS` only when Engine says the settings file was written), `SBX_SANDBOX` (the sandbox name, given by Engine), shell variables, `SBX_COMMAND` (the launch command, given by Engine only for console sessions; removed otherwise); the config's `environment` — strings as is, alias strings expanded to full paths against the profile and session folder Engine gives, `file` sources read and trimmed, `env` sources from the session host's environment, a missing or empty source refused with the var and source named.
- Notes: values read from sources live only in memory and the container's environment block; never logged, never written.
- Depends on: Interop, ContainerSpecBuilder (readability), Shells.

### SessionRunner

Role: run one session's container on the host console — spawn, connect, wait, stop.

- Holds: spawn through `IContainerLauncher` (the only place a container starts); inherit mode (container shares the session host's console); VT relay mode — the session host relays between the host console and `ptybridge.exe` in the container, for git-bash (host console to raw VT and UTF-8, line feeds without an added carriage return, input and output pumps, resize forwarded in-band as `ESC ] 777 ; rows ; cols BEL`); non-console stdin passed through; wait for the shell's exit or the stop signal, killing the container on stop; console modes restored and the shell's exit code returned in every case.
- Runs in: the session host, for the session's lifetime — containers end with their launcher (S8) and their console (S9). S1–S9: stages of the MXC feasibility experiment, findings in `mxc/experiment-feasibility/results.md`.
- Notes: a running session is the session host + container init + shell (+ ptybridge) + the user's processes. From the spike launcher's `PtyBridgeSession`/`ConsoleModes`, with its two fixes kept: take the container's streams before waiting on it; leave `CONIN$`/`CONOUT$` open after restoring modes (closing under a pending read blocks). Session host ignores Ctrl+C itself; the shell gets it.
- Depends on: ContainerLauncher, Interop.

### Interop

Role: Win32 access the engine needs beyond .NET's own APIs.

- Holds: CsWin32-generated P/Invoke (`NativeMethods.txt`) and thin safe wrappers: console modes and code pages, `CreateEnvironmentBlock` for the current user, junction creation/inspection/removal (reparse points), hardlink creation and file identity (`GetFileInformationByHandle`), named events, process start time and termination, `SetConsoleCtrlHandler`.
- Notes: wrappers return .NET types and throw `Win32Exception`; no sandbox concepts.
- Depends on: nothing.

### CLI

Role: command-line interface.

- Holds: argument parsing, output and exit codes; one-line errors; the "starting another session" notice; bare `sbx` opens the TUI.
- Runs: one process per command, exits when done; `sbx start` stays up as its session's host.
- Notes: never prints a stack trace (spec, CLI).
- Depends on: Engine.

### TUI

Role: the fullscreen UI in `specs/tui/spec.md`.

- Holds: Terminal.Gui v2 app, screens, key bindings, the hand-over of the terminal to a session and back (`specs/tui/spec.md`).
- Notes: long engine calls run via `Task.Run` behind a progress view. While a session runs, the TUI process is its session host.
- Depends on: Engine, through `IEngine`.
- Must not depend on: any module below Engine.

### ContainerInit

Role: container init (see Module overview).

- Holds: ignore Ctrl+C for itself; create the folder `GetTempPath` returns; start the shell command line on the same console with inherited handles; wait; exit with the shell's exit code.
- Runs in: the container, as long as the shell — MXC creates the AppContainer's moniker inside the spawn call, so only a process in the container can create its temp folder before the shell needs it (spec, Session start sequence).
- Notes: dispatched first thing in `Main` (`sbx _container-init -- <command line>`), before any engine or MXC initialization — fast start, and nothing that needs the temp folder. Hidden from help.
- Depends on: Interop.
- Must not depend on: Engine, ContainerLauncher.

### ptybridge

Role: run bash on a Cygwin pseudo-terminal inside the container (git-bash).

- Holds: `forkpty` for the given program; stdin ↔ master relay; in-band resize (`ESC ] 777 ; rows ; cols BEL` → `TIOCSWINSZ`); child-exit watch (SIGCHLD + 200 ms poll), 300 ms drain; returns the child's exit code.
- Runs in: the container, as long as bash — Cygwin programs on a Windows console hang in the container (S4).
- Notes: C, built in MSYS2 (same runtime ABI as the bundle's); shipped in the Git bundle (`usr\bin`). From `poc/mxc-feasibility/ptybridge`.
- Depends on: Git bundle's runtime.

## Git bundle

Goal: a Git for Windows that runs inside the container, for every shell — git-bash's bash and tools, and `git` on `PATH` in cmd and PowerShell.

- Holds: PortableGit v2.98.0-rc0.windows.1 (checksum-verified) + our own build of its runtime, `usr\bin\msys-2.0.dll` + `ptybridge.exe`; a provenance file (`sbx-bundle.json`: release tag, PortableGit checksum, runtime commit, patches).
- Built by: `tools/build_runtime.py` (the runtime, in MSYS2, ~15 min) → `tools/build_ptybridge.py` → `tools/build_bundle.py` (unpacks PortableGit, overlays the runtime after checking it against its build record, adds ptybridge, writes provenance).
- Notes: launched as `usr\bin\bash.exe --login` — Git's `bin\bash.exe` stub starts a bash that can't fork in the container (S4). `post-install.bat` runs once at `sbx install`, on the host.

### Why we build it ourselves

- Git for Windows releases before v2.98.0-rc0 can't start in an AppContainer at all (mxc#1061). The fix, git-for-windows/msys2-runtime #148, first shipped in v2.98.0-rc0 — a pre-release (2026-12-03). Until then we built the runtime from #148 ourselves.
- v2.98.0-rc0 runs in the container, but native (non-Cygwin) console programs started from git-bash get pipes instead of a console: anything needing a console — full-screen programs, interactive CLIs — hangs or misbehaves. Our runtime build carries one patch that fixes this.

### How we found out (2026-12-07/08)

1. S74/S75 (a full-screen test app, `Sbx.TuiProbe`) passed in cmd and PowerShell, hung in git-bash: the app drew nothing.
2. Inside a git-bash session, a native program reported `[Console]::IsOutputRedirected` = True — no console. `CreatePseudoConsole()` worked in the container; `MSYS=enable_pcon` and `winpty` didn't help.
3. Cygwin gives a native program started from a pty a pseudo console (ConPTY) in `fhandler_pty_slave::setup_pseudoconsole()` (`winsup/cygwin/fhandler/pty.cc`). Its first step opens `HKCU\Console` and returns false, silently, if it can't.
4. In the sandbox, `reg query HKCU\Console` → Access is denied.
5. Confirmed: granting `ALL APPLICATION PACKAGES` read on `HKCU\Console` (temporary, reverted) made S74/S75 pass in git-bash with the stock runtime.

### The patch

- File: `tools/runtime-patches/0001-Cygwin-pty-don-t-give-up-on-pseudo-console-when-HKCU.patch`, applied to git-for-windows/msys2-runtime at `2fa60dfe` (v2.98.0-rc0's runtime commit, the merge of #148).
- Change: one condition in `setup_pseudoconsole()`. Cygwin reads `HKCU\Console` only to check `ForceV2` — 0 means "Use legacy console", a mode pseudo console doesn't work with. Before: key unreadable → no pseudo console. After: key unreadable → treated like `ForceV2` unset, i.e. the modern console → pseudo console set up.
- Effect: native console programs under git-bash in a sandbox get a real console; full-screen programs draw, follow resizes and exit (S74/S75 pass in git-bash, `HKCU\Console` unreadable). Machines with the legacy console enabled keep their readable `ForceV2 = 0` and today's behaviour. The legacy console itself is deprecated (Microsoft, December 2023) and no longer installed by default.

### Until upstream ships it

- The same change is offered upstream: [git-for-windows/msys2-runtime#152](https://github.com/git-for-windows/msys2-runtime/pull/152) (open).
- Once #152 is merged and in a Git for Windows release, use that release as is: move the bundle to it, delete `tools/runtime-patches/` and `tools/build_runtime.py`, drop the runtime overlay from `tools/build_bundle.py` and the runtime fields from the provenance (`BundleProvenance`, E35).
- Prefer a stable release over v2.98.0-rc0 once one has #148. Keep `ptybridge.exe` unless the Cygwin-on-console hang (S4) is fixed too; report that hang upstream.
- Build the bundle in CI; check redistribution licence obligations (Git for Windows; the patched runtime while we ship it) before distributing outside the team.

## Contracts

Shared types (`Sbx.Engine`):

```csharp
public sealed record SandboxRef(string ProjectFolder, string? ConfigPath);   // ConfigPath null = <folder>\.sbx\config.json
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

### CLI / TUI → Engine

```csharp
public interface IEngine                                         // implemented by Engine; faked in TUI tests
{
    bool IsInstalled { get; }
    void Install();                                              // throws NotSupportedHost, …
    string Init(string projectFolder);                           // path of the written config
    StartPlan PrepareStart(SandboxRef sandbox);                  // start checks; throws StartRefused
    int RunSession(StartPlan plan, CancellationToken stop);      // blocks until the shell exits; returns its code
    StopResult Stop(SandboxRef sandbox);
    SandboxStatus Status(SandboxRef sandbox);
    IReadOnlyList<SandboxListing> List();                        // history + orphan profiles
    RemoveReport Remove(SandboxRef sandbox);                     // what it deleted; partial on locked files
    RemoveReport RemoveOrphan(string profileId);
    RemoveReport RemoveAll();
    UninstallReport Uninstall();                                 // includes the install folder to print
    ConfigDocument OpenConfig(string configPath);                // for editing; throws ConfigException
    void SaveConfig(ConfigDocument doc);
    SettingsDocument OpenSettings();                             // user settings, for editing; throws ConfigException
    void SaveSettings(SettingsDocument doc);
    IReadOnlyList<ShellInfo> Shells();                           // kind, full name, found on this machine
}
public sealed record StartPlan(SandboxConfig Config, SandboxEntry Sandbox, ResolvedEnvironment Environment,
    bool AnotherSessionRunning, IReadOnlyList<string> Warnings)
{
    LaunchCommand? Command { get; }                              // effective: settings over config; null = none
}
public sealed record LaunchCommand(string Text, LaunchCommandSource Source);   // Source: Settings or Config — logged, Text never
public abstract record SandboxListing
{
    public sealed record Sandbox(SandboxRef Ref, SandboxState State, DateTimeOffset? LastStart) : SandboxListing;
    public sealed record OrphanProfile(string ProfileId, long SizeBytes) : SandboxListing;
}
```

- `StartPlan` can only come from `PrepareStart`: `RunSession` never sees an unchecked config or an unread source.
- `RunSession` runs on the caller's console; the TUI calls it after handing over the terminal. A session that fails to start throws `SessionFailed`, which names the session log.
- An orphaned profile has no `SandboxRef` — the listing variant says which kind a row is, so `Remove` can't be called for an orphan.

### Engine → Config

```csharp
public static class ConfigLoader
{
    static LoadResult Load(SandboxRef sandbox);                  // throws ConfigException naming key or mount
    static string Scaffold(string projectFolder);                // refuses an existing file
}
public sealed record LoadResult(SandboxConfig Config, IReadOnlyList<string> Warnings);
public sealed record SandboxConfig(...) { string? Command { get; init; } }   // null = none (absent, empty, whitespace)
public sealed record UserSettings(string? Command)                // null = none
{
    static UserSettings Load(DataFolder data);                   // missing file → empty; throws ConfigException naming the file
}
```

- `PrepareStart` loads both, picks the effective command, refuses on either's `ConfigException`. `RunSession` passes it to SessionEnvironment only when the host console's input is a console.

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

### Engine → ContainerSpecBuilder, SessionEnvironment

```csharp
public static class ContainerSpecBuilder { ContainerSpec Build(SandboxConfig c, ProfilePaths p, InstallLayout install, ushort? proxyPort); }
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
- ContainerSpecBuilder builds the spec without environment; Engine adds the environment (`spec with { Environment = … }`) — `IsReadable` is needed first.

### Engine → Proxy

```csharp
public sealed class SessionProxy : IAsyncDisposable
{
    static Task<SessionProxy> StartAsync(NetworkPreset preset, ILogger log, CancellationToken ct);   // only for ClaudeApiOnly
    ushort Port { get; }
}
```

### Engine → SessionRunner → ContainerLauncher

```csharp
public static class SessionRunner { int Run(IContainerLauncher launcher, ContainerSpec spec, AttachMode mode, WaitHandle stop); }
public enum AttachMode { Inherit, VtRelay }

public interface IContainerLauncher { IContainerProcess Spawn(ContainerSpec spec, Stdio stdio); }   // Stdio: Inherit | Pipes
public interface IContainerProcess : IDisposable { uint Id { get; } Stream? Input { get; } Stream? Output { get; }
    Stream? Error { get; } Task<int> WaitAsync(CancellationToken ct); void Kill(); }
public static class ContainerPlatform { void Check(); }   // throws NotSupportedHost naming the requirement
```

- `Spawn` refuses any tier but `BaseContainer`.
- `SessionRunner.Run` kills the container when `stop` is signalled and always restores the console.

### ContainerInit

Command line: `sbx.exe _container-init -- <shell command line>`. Exit code: the shell's; 125 for its own failure (message on stderr). Contract with the shell: same console, same environment, working directory unchanged.

### SessionRunner ↔ ptybridge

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
public sealed class SessionFailed(string message, string logPath) : SbxException(message) { public string LogPath => logPath; }
```

CLI prints `error: <message>` and exits 1; any other exception: one line naming the log file, exit 1, stack trace only in the log. TUI shows the same message in a dialog.

### Configuration

- Per sandbox: the config file (spec, Configuration).
- Global data: `%LOCALAPPDATA%\sbx-data\`, or `SBX_DATA` (spec, Data folder; resolved once, in `DataFolder.Default`) — `installed.json`, `p\` (profiles and their entry files), `sessions\` (records), `logs\`, `settings.json`. Not user-editable except through sbx — `settings.json` excepted (spec, User settings). Outside every grant.
- Install folder: `%LOCALAPPDATA%\sbx\current\` when installed by Setup, else wherever sbx.exe sits (dev builds, the test zip); always found from `sbx.exe`'s own path ([distribution](distribution/spec.md)).

### Logging

`Microsoft.Extensions.Logging` with a file provider: `%LOCALAPPDATA%\sbx-data\logs\sbx.log` for commands, `logs\session-<id>.log` per session (start sequence, container spec summary, proxy decisions, stop). `--verbose` adds stderr output. Environment values are never logged, only names.

### Async and threading

- Async with `CancellationToken` at I/O: proxy, VT relay pumps, container wait.
- Engine API is synchronous at the top (`RunSession` blocks for the session); the TUI calls long operations through `Task.Run`.

### Units

- Paths: absolute, `Path.GetFullPath`-normalized strings; compared `OrdinalIgnoreCase`.
- PIDs `uint` (MXC's type); ports `ushort`; times `DateTimeOffset` UTC.
- Windows handles: `SafeHandle` subclasses from CsWin32, disposed deterministically.

### Testing

- Unit: xUnit, `Sbx.Engine.Tests` and `Sbx.Tests`. Fakes for `IContainerLauncher`, ListingDenies' filesystem view and `IEngine` (TUI tests); no MXC in unit tests.
- System: xUnit, `Sbx.SystemTests` — launches the installed `sbx.exe` only; no project reference to `Sbx.Engine` or `Sbx`. Console tests drive `sbx start` through a ConPTY (Windows' pseudo-console API) from the test. Opt-in (`SBX_SYSTEM_TESTS=1`) — the suite wipes sbx's data folder.

## Resolved decisions

- Container init is a sbx command itself (`_container-init`). 
  Optimised for: no extra binary. Sacrificed: .NET start-up per session (not measured), and a packaging rule — native libraries beside the exe, never unpacked to temp. Rejected: creating the folder from outside (races the shell), a PowerShell one-liner (+0.3–1 s), a separate native helper (one more binary).

- One proxy per session, in the session host (spec, Network isolation). Rejected: shared background proxy — needs a control channel and policy registration, and one fault reaches every sandbox.

- Stop by signal, then kill — named stop event, 5 s grace, then terminate the session host. Optimised for: the host console is restored (a killed git-bash session would leave it in raw VT mode). Sacrificed: a record + event per session.

- Win32 via CsWin32. Standard generator; typed structs and `SafeHandle`s.

- MXC confined to ContainerLauncher behind a neutral container spec — the SDK is young (1.x, changes per release).

- History as one entry file per sandbox beside its profile, id hashed from folder + config path. Optimised for: no lock, no second store to drift from the profile folders. Sacrificed: `sbx list` reads one file per sandbox.

- `environment` sources read in SessionEnvironment, not a module of their own — it's their only consumer.

## Likely future changes

The modules each change should touch — if one touches more, revisit the split:
- New shell kind → Shells.
- A preset's domain list → Proxy.
- MXC SDK update → ContainerLauncher.
- New `environment` source → Config, SessionEnvironment.
- New TUI screen → TUI.

## Open decisions

None.

## Settled decisions

- Terminal.Gui v2 hand-over: no suspend API is needed — stop the app (`RequestStop`), dispose it (the terminal is restored), run the session on the bare console, then create a new app on the same TUI state. Keys typed meanwhile are flushed before the session. Verified by S64 on the VM (2026-12-07).
- TUI tests (spike 2026-12-07, Terminal.Gui 2.6.0): `Application.Create(VirtualTimeProvider)`, `Init("ansi")`, `Driver.SetScreenSize(80, 24)`, `Begin(root)`; keys via `InjectKey`; screen text via `Driver.ToString()`. Re-set the size before each read — the ANSI driver's size monitor resizes otherwise. Timeouts don't fire without `Run`, so the TUI takes a scheduler the tests advance by hand. Keys reach the focused view first, then bubble up to the window.
- CLI argument parsing: `System.CommandLine` 2.0.15.
- PSReadLine history: works in the sandbox profile (`AppData\Roaming\...\ConsoleHost_history.txt`, S54); no workaround.
- Container init start-up: ~140 ms per start (median 292 ms vs 151 ms for bare cmd) — keep it in `sbx.exe`.
- Session log retention: newest 50 session logs.
