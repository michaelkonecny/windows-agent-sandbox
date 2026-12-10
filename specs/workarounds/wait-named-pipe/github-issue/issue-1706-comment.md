# Draft comment for microsoft/mxc#1706

Target: https://github.com/microsoft/mxc/issues/1706 ("ProcessContainer: a named pipe with an ordinary name can be created but never opened (only LOCAL\ names work) — breaks MSBuild parallel builds").

Public; can be posted now (see [mxc-pipe-report](../../../mxc-pipe-report/README.md), Channel). Keep host-pipe material (pipes created outside the container) out of this comment.

Paste, don't attach — GitHub doesn't accept `.ps1` attachments: `repro/pipe-win32.ps1` and `repro/pipe-dotnet.ps1` into the placeholders in the Repro block. The output blocks below are from `output/` with container SIDs replaced.

---

Still reproduces on MXC 1.2.0. Raw Win32 calls narrow it down: the pipe *can* be opened with `CreateFile`. Only `WaitNamedPipe` misses it, and .NET Framework's client calls `WaitNamedPipe` first.

**Environment**
- Windows 11 Pro N 26H2, x64; OS build 26300.10248 for the probes, 26300.9974 for the impact runs
- MXC v1.2.0 (`wxc-exec.exe` 1.2.0+d666552e), `containment: process`, policy version 1.0.0
- Windows PowerShell 5.1 on .NET Framework 4.8.1; PowerShell 7.6 on .NET 10.0.16
- VS 2022 17.1.6 (MSBuild 17.1.0) and VS 2026 Build Tools 18.12.1 for the impact below

**What each call does with a plain name, inside the container**

One process creates `\\.\pipe\X`, then calls `WaitNamedPipe` and `CreateFile` on the same name. Kernel object names are from `NtQueryObject(ObjectNameInformation)` on the returned handles:

```
mxcrepro-97662ea6  CreateNamedPipe  OK   object=\Device\NamedPipe\Sessions\1\AppContainerNamedObjects\<container SID>\mxcrepro-97662ea6
mxcrepro-97662ea6  WaitNamedPipe    FAIL err=2
mxcrepro-97662ea6  CreateFile       OK   object=\Device\NamedPipe\Sessions\1\AppContainerNamedObjects\<container SID>\mxcrepro-97662ea6
mxcrepro-97662ea6  GetFiles(name)   found 0
mxcrepro-97662ea6  GetFiles(all)    listed as: Sessions\1\AppContainerNamedObjects\<container SID>\mxcrepro-97662ea6
LOCAL\mxcrepro-97662ea6  CreateNamedPipe  OK   object=\Device\NamedPipe\Sessions\1\AppContainerNamedObjects\<container SID>\mxcrepro-97662ea6
LOCAL\mxcrepro-97662ea6  WaitNamedPipe    OK
LOCAL\mxcrepro-97662ea6  CreateFile       OK   object=\Device\NamedPipe\Sessions\1\AppContainerNamedObjects\<container SID>\mxcrepro-97662ea6
```

- `CreateNamedPipe` and `CreateFile` both redirect a plain name into the container's namespace.
- `WaitNamedPipe` doesn't: `ERROR_FILE_NOT_FOUND` for a pipe that exists and has a free instance.
- With `LOCAL\` all three agree.
- A search by name (`Directory.GetFiles(@"\\.\pipe\", name)`, i.e. `FindFirstFile`) doesn't find the pipe either: the pipe file system lists it under its full container path, not the name it was created with.
- On the host every call succeeds (object `\Device\NamedPipe\<name>`; the search finds 1, listed as `<name>`).
- Same result with `processContainer.captureDenials` in `mode: "allow"`, which lets every otherwise-denied access through. So it isn't an access denial.

In a plain AppContainer without MXC (`CreateAppContainerProfile` + `SECURITY_CAPABILITIES`), plain-name `CreateNamedPipe` fails with `ERROR_ACCESS_DENIED`, which matches the [pipe-names docs](https://learn.microsoft.com/en-us/windows/win32/ipc/pipe-names) (AppContainers use `LOCAL\`). So the plain-name redirect comes from MXC, and it covers create and open but not wait.

**Why .NET Framework hangs, and .NET doesn't in this case**

- .NET Framework's `NamedPipeClientStream.Connect(int)` calls `WaitNamedPipe` before `CreateFile`, and treats `ERROR_FILE_NOT_FOUND` as "server not created yet, keep looping" until the timeout ([reference source, Pipe.cs](https://github.com/microsoft/referencesource/blob/b31308b03e8bd5bf779fb80fda71f31eb959fe0b/System.Core/System/IO/Pipes/Pipe.cs#L1187-L1192)):
  ```csharp
  // Wait for pipe to become free (this will block unless the pipe does not exist).
  if (!UnsafeNativeMethods.WaitNamedPipe(m_normalizedPipePath, timeout - elapsed)) {
      int errorCode = Marshal.GetLastWin32Error();
      // Server is not yet created so let's keep looping.
      if (errorCode == UnsafeNativeMethods.ERROR_FILE_NOT_FOUND) {
  ```
- .NET (dotnet/runtime) calls `CreateFile` first and uses `WaitNamedPipe` only after `ERROR_PIPE_BUSY` ([NamedPipeClientStream.Windows.cs](https://github.com/dotnet/runtime/blob/ddbb71229ce0fac35d2bc4b2ce519b99d52c53fa/src/libraries/System.IO.Pipes/src/System/IO/Pipes/NamedPipeClientStream.Windows.cs#L113-L136)).

Measured, same script (`pipe-dotnet.ps1`: create a server, `Connect(3000)` from the same process), default DACL:

| client runtime | plain name, in container | `LOCAL\` name, in container | plain name, on host |
| --- | --- | --- | --- |
| Windows PowerShell 5.1 (.NET Framework 4.8.1) | `TimeoutException` after 3085 ms | OK, 0 ms | OK, 11 ms |
| PowerShell 7.6 (.NET 10.0.16) | OK, 10 ms | OK, 0 ms | OK, 10 ms |

The `pipe.ps1` in the issue body runs under Windows PowerShell 5.1, so it exercises the .NET Framework path.

**Fixing the wait alone won't make MSBuild `/m` work**

MSBuild's node server creates its pipe with a DACL granting only the token owner ([NodeEndpointOutOfProcBase.cs](https://github.com/dotnet/msbuild/blob/d6f18e4cf3fcd24aa70b59d4d5782ff6fbdb17d3/src/Framework/BackEnd/NodeEndpointOutOfProcBase.cs#L236-L246)). In an AppContainer the access check also needs the container SID (or ALL APPLICATION PACKAGES), so the connect is denied. Same script, pipe created with that DACL:

| client runtime | plain name, in container | `LOCAL\` name, in container | plain AppContainer, `LOCAL\` name | plain name, on host |
| --- | --- | --- | --- | --- |
| Windows PowerShell 5.1 (.NET Framework 4.8.1) | `TimeoutException` (the wait) | `UnauthorizedAccessException` | `UnauthorizedAccessException` | OK |
| PowerShell 7.6 (.NET 10.0.16) | `UnauthorizedAccessException` | `UnauthorizedAccessException` | not run | OK |

- The denial shows up in a plain AppContainer too, so it's Windows' AppContainer access check, not MXC. It's on MSBuild's side to grant the container; noting it here because it hides behind the `WaitNamedPipe` bug.
- It probably explains the issue's `dotnet build` failure and dotnet/msbuild#15044 ("Access to the path is denied"): the .NET client gets past the wait and is then denied. Inferred from the matching message; we didn't run `dotnet build`.
- Through our own launcher, with `WaitNamedPipe` patched in-process to retry as `LOCAL\`, `MSBuild.exe /m:2` stopped hanging and failed instead: 10 node connects refused with `Access to the path is denied`, then `FAILED TO CONNECT TO A CHILD NODE`.

**Impact on .NET Framework tools** (seen through our own MXC-based launcher, MXC SDK 1.1.0/1.2.0, not re-run under bare `wxc-exec`)
- `MSBuild.exe x.sln /m` (C++ solution; VS 2022 17.1 and VS 2026 Build Tools 18.12) hangs indefinitely rather than failing: still running after 330 s. With `MSBUILDDEBUGCOMM=1` the trace shows `Failed to connect to pipe MSBuild<pid>. The operation has timed out.` every 30 s, and a new worker node is started each time. C++ projects can't use `dotnet build` (`MSB4278`), so `/m:1` is the only workaround.
- `devenv.com x.sln /Build` (VS 2022 17.1) hangs at the first C++ project: devenv always requests an out-of-process MSBuild node (node 2), even with "maximum number of parallel project builds" set to 1, and each connect times out the same way.
- VS ServiceHub, through the search-by-name gap above, not `WaitNamedPipe`: its client polls `Directory.GetFiles(@"\\.\pipe\", <controller pipe>)` before connecting, never sees the container's pipe, and the controller exits after 15 s idle. Result: `ControllerConnectionTimeoutException` in 24 of 24 sandboxed devenv sessions we checked, ServiceHub packages fail to load, devenv starts slowly.

**Suggested fix:** resolve `WaitNamedPipe` names the same way `CreateFile` already does inside the container, and let a by-name search of `\\.\pipe\` find the container's pipes under the names they were created with.

<details><summary>Repro: policy and probe</summary>

`C:\mxc-pipe-repro\policy.json`:

```json
{
  "version": "1.0.0",
  "containment": "process",
  "process": { "timeout": 120000, "inheritDefaultEnv": true, "env": [] },
  "filesystem": { "readwritePaths": ["C:\\mxc-pipe-repro"] },
  "ui": { "disable": false },
  "telemetry": { "enabled": false }
}
```

`ui.disable: false` is needed: without it `powershell.exe` exits with `STATUS_DLL_INIT_FAILED`.

```
wxc-exec.exe C:\mxc-pipe-repro\policy.json -- C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\mxc-pipe-repro\pipe-win32.ps1
```

```
wxc-exec.exe C:\mxc-pipe-repro\policy.json -- C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\mxc-pipe-repro\pipe-dotnet.ps1
wxc-exec.exe C:\mxc-pipe-repro\policy.json -- "C:\Program Files\PowerShell\7\pwsh.exe" -NoProfile -ExecutionPolicy Bypass -File C:\mxc-pipe-repro\pipe-dotnet.ps1
```

`pipe-win32.ps1` (its first statement creates the AppContainer temp folder, which `Add-Type` needs and MXC doesn't create):

```powershell
(paste repro/pipe-win32.ps1)
```

`pipe-dotnet.ps1`:

```powershell
(paste repro/pipe-dotnet.ps1)
```

</details>
