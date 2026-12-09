# MSRC report draft — AppContainer can probe and wait on host named pipes it has no access to

Submit at https://msrc.microsoft.com/create-report. Not for any public channel.

## Form fields

- Product: Windows (AppContainer / named pipes). Seen first under MXC (microsoft/mxc) process containers; reproduces in a plain AppContainer without MXC.
- Type of issue: information disclosure across the AppContainer boundary (side channel).
- Expected severity (reporter's view): low. Pipe names are already enumerable from an AppContainer (see Context), so what's new is per-pipe instance state and a wake-up signal.

## Title

AppContainer process can test and wait on the instance state of host named pipes whose DACL denies it (WaitNamedPipe)

## Summary

From inside an AppContainer, `WaitNamedPipeW("\\.\pipe\<name>")` resolves `<name>` in the global pipe namespace and answers regardless of the pipe's DACL:

- `TRUE` if the host pipe exists and has a free instance,
- `ERROR_SEM_TIMEOUT` (121) after the timeout if it exists and all instances are busy,
- `ERROR_FILE_NOT_FOUND` (2) if it doesn't exist.

With a long timeout it blocks until the host pipe gets a free instance, so the container learns when a host server creates an instance or finishes with a client. That holds for pipes whose DACL grants AppContainers nothing; `CreateFile` on the same pipes correctly fails with `ERROR_ACCESS_DENIED`.

## Environment

- Windows 11 Pro N, version 26H2, OS build 26300.9974, x64
- MXC v1.2.0 (`wxc-exec.exe` 1.2.0+d666552e, the v1.2.0 tag), `containment: process`, policy version 1.0.0
- Plain AppContainer control: `CreateAppContainerProfile` + `CreateProcess` with `PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES`, no capabilities
- Probes in Windows PowerShell 5.1 (C# via `Add-Type`), unelevated, single user

## Steps to reproduce

Attached repro folder (`repro/`). Put it at a path without spaces, e.g. `C:\mxc-pipe-repro`.

Without MXC:

```
powershell -ExecutionPolicy Bypass -File C:\mxc-pipe-repro\appcontainer-plain.ps1
```

With MXC:

```
powershell -ExecutionPolicy Bypass -File C:\mxc-pipe-repro\run.ps1 -WxcExec <path>\wxc-exec.exe
```

What the host side does (`appcontainer-plain.ps1`, `run.ps1`, the "hostpipe" case):

1. As the interactive user, create three pipes, each `PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED`, with a low-integrity write label `S:(ML;;NW;;;LW)`:
   - `mxcrepro-host-deny-<id>`: DACL `D:P(A;;GA;;;SY)(A;;GA;;;<user SID>)` — no AppContainer access. 1 instance, free.
   - `mxcrepro-host-ac-<id>`: same plus `(A;;GRGW;;;AC)` (ALL APPLICATION PACKAGES). Positive control.
   - `mxcrepro-host-busy-<id>`: DACL as `deny`, max 2 instances. The host opens the first instance itself, so none is free.
   - `mxcrepro-host-absent-<id>`: never created. Negative control.
2. Start the AppContainer process running `hostpipe-client.ps1 -Id <id>`. For each name it calls `WaitNamedPipeW(name, 500)` and `CreateFileW(name, GENERIC_READ|GENERIC_WRITE, OPEN_EXISTING)`.
3. MXC run only: the container writes a marker file, then calls `WaitNamedPipeW(busy, 10000)`; the host creates the second instance of `busy` 1000 ms after the marker appears.

## Actual

MXC process container (`output/hostpipe.txt`):

```
--- host pipes, seen from the container
mxcrepro-host-deny-dc2c471a  WaitNamedPipe(500 ms)  OK  after 38 ms
mxcrepro-host-ac-dc2c471a  WaitNamedPipe(500 ms)  OK  after 0 ms
mxcrepro-host-busy-dc2c471a  WaitNamedPipe(500 ms)  FAIL err=121  after 502 ms
mxcrepro-host-absent-dc2c471a  WaitNamedPipe(500 ms)  FAIL err=2  after 0 ms
mxcrepro-host-deny-dc2c471a  CreateFile  FAIL err=5
mxcrepro-host-ac-dc2c471a  CreateFile  OK object=\Device\NamedPipe\mxcrepro-host-ac-dc2c471a
mxcrepro-host-busy-dc2c471a  CreateFile  FAIL err=5
mxcrepro-host-absent-dc2c471a  CreateFile  FAIL err=2
--- waiting on the busy host pipe; the host adds a free instance 1000 ms after the marker file appears
mxcrepro-host-busy-dc2c471a  WaitNamedPipe(10000 ms)  OK  after 1051 ms
```

Plain AppContainer, no MXC (`output/appcontainer-plain.txt`), same pattern:

```
mxcrepro-host-deny-7dd5c015  WaitNamedPipe(500 ms)  OK  after 28 ms
mxcrepro-host-ac-7dd5c015  WaitNamedPipe(500 ms)  OK  after 0 ms
mxcrepro-host-busy-7dd5c015  WaitNamedPipe(500 ms)  FAIL err=121  after 506 ms
mxcrepro-host-absent-7dd5c015  WaitNamedPipe(500 ms)  FAIL err=2  after 0 ms
mxcrepro-host-deny-7dd5c015  CreateFile  FAIL err=5
```

## Expected

An AppContainer learns nothing about a host pipe whose DACL grants it no access beyond what `CreateFile` already returns. In particular, no free/busy state and no way to block until the host pipe changes state.

## Impact

- Free/busy state of any host pipe, by name, whatever its DACL: e.g. whether a privileged service's pipe is currently serving a client.
- A wake-up signal: `WaitNamedPipe` with a long timeout returns when a host server adds or frees an instance. That lets an AppContainer time its actions to host activity, or watch when a host process starts serving.
- No access to pipe data, no impersonation, no write. We found no way to escalate from this.

## Context (what is already visible, for triage)

- Pipe names: listing `\\.\pipe\` from inside the AppContainer returns the host's pipes (MXC: 127 entries incl. `InitShutdown`, `lsass`, `ntsvcs` and our three test pipes; plain AppContainer: 133, same names). Existence alone is therefore not new.
- Existence also shows in `CreateFile`'s error: `ERROR_ACCESS_DENIED` for an existing pipe, `ERROR_FILE_NOT_FOUND` for an absent one.
- What `WaitNamedPipe` adds: instance availability, and the ability to wait for it.

## Related functional bug (MXC)

Inside an MXC process container, MXC redirects plain-name `CreateNamedPipe` and `CreateFile` into the container's namespace (`\Device\NamedPipe\Sessions\<n>\AppContainerNamedObjects\<container SID>\<name>`), but `WaitNamedPipe` still resolves globally. Result: `WaitNamedPipe` returns `ERROR_FILE_NOT_FOUND` for a pipe the same process just created. .NET Framework's `NamedPipeClientStream.Connect` calls `WaitNamedPipe` first and loops on that error, so MSBuild.exe's worker-node handshake never connects. Public issue: https://github.com/microsoft/mxc/issues/1706.

A plain AppContainer instead refuses plain-name `CreateNamedPipe` with `ERROR_ACCESS_DENIED`, so the redirect is MXC's.

We'd like to add the functional root cause (the mismatch between `WaitNamedPipe` and `CreateFile`, without the host-pipe material above) to that public issue. Please tell us if you'd rather we wait.

## Attachments

- `repro/`: `run.ps1` (host side, MXC), `appcontainer-plain.ps1` (host side, no MXC), `hostpipe-client.ps1`, `pipe-win32.ps1` (container side).
- `output/hostpipe.txt`, `output/appcontainer-plain.txt`, `output/policy-min.json` (the MXC policy used).
