# Workaround `wait-named-pipe`

Goal: .NET named-pipe connects between processes of one sandbox work — `msbuild /m`, devenv's MSBuild nodes (.NET Framework); Roslyn's `MSBuildWorkspace` and anything else using `PipeOptions.CurrentUserOnly` (.NET 5 and later, "modern .NET" below).

Listed in [spec](../../spec.md), Workarounds. Evidence: [experiment-pipe-hook results](../evidence/vs-cpp-build/experiment-pipe-hook/results.md) (.NET Framework); GitHub issue #1 and the spike under Evidence, modern .NET.

## What it fixes

- Gap 1: `WaitNamedPipe` looks for `\\.\pipe\<name>` outside the container's namespace, where `CreateNamedPipe` put it ([analysis](../evidence/vs-cpp-build/analysis.md), Named pipes). A .NET Framework client (`NamedPipeClientStream.Connect`) waits first and never gets to open the pipe — `msbuild /m` hangs waiting for its nodes.
- Gap 2: a pipe whose DACL (the pipe's access list) grants only the user can't be opened by another process of the same sandbox. An AppContainer client's access check also needs its container SID (the security ID every process of one sandbox shares), so the open is denied. Hit by:
  - MSBuild's node pipes (.NET Framework), explicit DACL.
  - Modern .NET's `PipeOptions.CurrentUserOnly`: the runtime gives the pipe one entry, the user's SID. Roslyn uses it unconditionally (`NamedPipeUtil`), so `MSBuildWorkspace` can't reach its BuildHost: `The build host was started but we were unable to connect to it's pipe`.
- Remove when: `WaitNamedPipe` resolves names in process containers as `CreateNamedPipe` does, and the container SID is granted with the user — by Windows, or for `CurrentUserOnly` by the .NET runtime.

## How it fixes it

- Waits: retries a plain `\\.\pipe\<name>` as `\\.\pipe\LOCAL\<name>`, which names the same pipe and works with `WaitNamedPipe`; falls back to the original name when that isn't found.
- Pipe creation: adds a read/write allow entry for the creating process's own container SID to an explicit DACL. Read covers `READ_CONTROL`, which a `CurrentUserOnly` client needs to check the pipe's owner; the owner stays the user.
- Reaches: every .NET process of the session — .NET Framework and modern .NET, both loading the hook DLL as their profiler. Native programs aren't hooked.
- Notes: only the same container gains access — other sandboxes have other SIDs; host processes are checked against the user entries as before.

## How it is implemented

- [workaround-hooks DLL](../workaround-hooks-dll-spec.md), switched on by `wait-named-pipe` in `SBX_WORKAROUND_HOOKS`.
- Loading: `COR_*` variables (.NET Framework), as for every profiler-loaded hook workaround; `CORECLR_*` variables (modern .NET), only with this workaround on ([spec](../../spec.md), Session environment).
- `src/workaround-hooks/workaround-hooks.cpp`: `HookWaitNamedPipeW` on `kernelbase!WaitNamedPipeW`; `HookCreateNamedPipeW` on `kernelbase!CreateNamedPipeW`, using `WithContainerAccess` (copies the DACL, adds the ACE with `SetEntriesInAclW`). The DACL hook is attached only when the process has a container SID.
- Engine: `Workaround.WaitNamedPipe`; `WorkaroundHooks` sets the DLL's session variables.
- Log (`SBX_WORKAROUND_HOOKS_LOG=1`): `wait #n <name> local=…`, `dacl #n <name>`.
- Tests: E80–E82, E109 (`tests/Sbx.Engine.Tests`, native); S92, S93 (system); .NET Framework in-sandbox runs in the experiment.

## Evidence, modern .NET

Spike, 2026-12-27: sbx 0.1.4 build, the workaround on and the `CORECLR_*` variables set by hand in the config's `environment`; .NET SDK 10.0.405, runtime 10.0.16; Microsoft.CodeAnalysis.Workspaces.MSBuild 5.13.0, Microsoft.Build.Locator 1.11.2.

- A `CurrentUserOnly` pipe server and a child connecting to it: off → `UnauthorizedAccessException`; on → connected.
- `MSBuildWorkspace.OpenSolutionAsync` on a one-project console solution: off → the BuildHost pipe error above; on → loaded (1 project, 4 documents).
- Hook log: the DLL loaded both into apphost exes and into `dotnet.exe` (BuildHost), `hooked wait dacl`; one `dacl` line per BuildHost pipe.
- `dotnet build` (build servers on) succeeded with the workaround off as well, so it proves nothing about the compiler server; not pursued.
