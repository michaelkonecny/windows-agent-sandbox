# Workaround `find-named-pipe`

Goal: a .NET Framework process that checks for a pipe by searching the pipe file system finds its own container's pipes — devenv's ServiceHub, and the packages that need it.

Listed in [spec](../../spec.md), Workarounds. Evidence: [results](../evidence/vs-cpp-build/experiment-pipe-hook/results.md), Follow-up: k2fem.sln.

## What it fixes

- Gap: the pipe file system lists a container's pipe as `Sessions\<session>\AppContainerNamedObjects\<container SID>\<name>`, so a search for `\\.\pipe\<name>` finds nothing (`ERROR_NO_MORE_FILES`).
- Symptom: ServiceHub's client (devenv's broker for out-of-process services) polls `Directory.GetFiles(@"\\.\pipe\", <name>)` before connecting to its controller's pipe. In the sandbox it never sees the pipe; the controller exits after 15 s idle; the client reports `ControllerConnectionTimeoutException` ("exited normally before accepting connection"); devenv's ServiceHub packages fail to load. Seen in 24 of 24 sandboxed devenv sessions checked; starts took 47–275 s.
- Knock-on: devenv reports a failed package load through a write to an invalid handle; the container enforces strict handle checks, so that write raises `0xC0000008` and sometimes kills devenv (2 of 4 runs). See [`vs-unicode-output`](../vs-unicode-output/spec.md) for strict handle checks.
- Remove when: the pipe file system lists, or finds by name, a container's pipes under the names they were created with.

## How it fixes it

- A search for one plain pipe — `\\.\pipe\<name>` or `\\?\pipe\<name>`, no wildcard, no `\` in `<name>` — that finds nothing is retried with the process's own container path: `Sessions?<session>?AppContainerNamedObjects?<SID>?<name>`, each `\` as `?` (a search pattern can't hold `\`).
- A hit is returned under the plain `<name>`, as on the host.
- Notes: only the process's own container — another sandbox's pipe has another SID. A search that finds something, or for any other path, is untouched.

## How it is implemented

- [workaround-hooks DLL](../workaround-hooks-dll-spec.md), switched on by `find-named-pipe` in `SBX_WORKAROUND_HOOKS`.
- `src/workaround-hooks/workaround-hooks.cpp`: `HookFindFirstFileW` and `HookFindFirstFileExW` on `kernelbase!FindFirstFileW` / `FindFirstFileExW` — both, since kernelbase's `FindFirstFileW` doesn't call the exported `FindFirstFileExW`. Shared retry: `FindInContainer`; retried on `ERROR_NO_MORE_FILES` or `ERROR_FILE_NOT_FOUND`. Attached only when the process has a container SID; session id from `ProcessIdToSessionId`, SID text from `ConvertSidToStringSidW`.
- `src/workaround-hooks/pipe_find.h`: `ContainerPipePattern` builds the pattern.
- Engine: `Workaround.FindNamedPipe`.
- Log: `find #n <name> in container`.
- Tests: E85 (`tests/workaround-hooks/pipe_find_test.cpp`); E80, E81.
