# Workaround `wait-named-pipe`

Goal: .NET Framework named-pipe connects work in the sandbox — `msbuild /m`, devenv's MSBuild nodes.

Listed in [spec](../../spec.md), Workarounds. Evidence: [experiment-pipe-hook results](../evidence/vs-cpp-build/experiment-pipe-hook/results.md).

## What it fixes

- Gap 1: `WaitNamedPipe` looks for `\\.\pipe\<name>` outside the container's namespace, where `CreateNamedPipe` put it ([analysis](../evidence/vs-cpp-build/analysis.md), Named pipes). A .NET Framework client (`NamedPipeClientStream.Connect`) waits first and never gets to open the pipe — `msbuild /m` hangs waiting for its nodes.
- Gap 2: MSBuild's node pipes carry a DACL (the pipe's access list) granting only the user. An AppContainer client's access check also needs its container SID (the security ID every process of one sandbox shares), so the open is denied.
- Remove when: `WaitNamedPipe` resolves names in process containers as `CreateNamedPipe` does, and the container SID is granted with the user.

## How it fixes it

- Waits: retries a plain `\\.\pipe\<name>` as `\\.\pipe\LOCAL\<name>`, which names the same pipe and works with `WaitNamedPipe`; falls back to the original name when that isn't found.
- Pipe creation: adds a read/write allow entry for the creating process's own container SID to an explicit DACL.
- Notes: only the same container gains access — other sandboxes have other SIDs; host processes are checked against the user entries as before.

## How it is implemented

- [workaround-hooks DLL](../workaround-hooks-dll-spec.md), switched on by `wait-named-pipe` in `SBX_WORKAROUND_HOOKS`.
- `src/workaround-hooks/workaround-hooks.cpp`: `HookWaitNamedPipeW` on `kernelbase!WaitNamedPipeW`; `HookCreateNamedPipeW` on `kernelbase!CreateNamedPipeW`, using `WithContainerAccess` (copies the DACL, adds the ACE with `SetEntriesInAclW`). The DACL hook is attached only when the process has a container SID.
- Engine: `Workaround.WaitNamedPipe`; `WorkaroundHooks` sets the DLL's session variables.
- Log (`SBX_WORKAROUND_HOOKS_LOG=1`): `wait #n <name> local=…`, `dacl #n <name>`.
- Tests: E80, E81 (`tests/Sbx.Engine.Tests`); in-sandbox runs in the experiment.
