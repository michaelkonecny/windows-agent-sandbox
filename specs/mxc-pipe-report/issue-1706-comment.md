# Draft comment for microsoft/mxc#1706

Target: https://github.com/microsoft/mxc/issues/1706 ("ProcessContainer: a named pipe with an ordinary name can be created but never opened (only LOCAL\ names work) — breaks MSBuild parallel builds").

Post after MSRC has answered the report in `msrc-report.md`; see README, Channel. Keep host-pipe material (pipes created outside the container) out of this comment: that part went to MSRC.

Attach, or paste from: `repro/pipe-win32.ps1`, `repro/pipe-dotnet.ps1`, `output/pipe-win32.txt`, `output/pipe-dotnet.txt`, `output/pipe-dotnet-core.txt`, `output/appcontainer-plain.txt` (first section only).

---

Still reproduces on MXC 1.2.0. Raw Win32 calls narrow it down: the pipe *can* be opened with `CreateFile`. Only `WaitNamedPipe` misses it, and .NET Framework's client calls `WaitNamedPipe` first.

**Environment**
- Windows 11 Pro N 26H2, OS build 26300.9974, x64
- MXC v1.2.0 (`wxc-exec.exe` 1.2.0+d666552e), `containment: process`, policy version 1.0.0
- Windows PowerShell 5.1 on .NET Framework 4.8.1; PowerShell 7.6 on .NET 10.0.16
- VS 2022 17.1.6 (MSBuild 17.1.0) and VS 2026 Build Tools 18.12.1 for the impact below

**What each call does with a plain name, inside the container**

One process creates `\\.\pipe\X`, then calls `WaitNamedPipe` and `CreateFile` on the same name. Kernel object names are from `NtQueryObject(ObjectNameInformation)` on the returned handles:

```
mxcrepro-70bff990  CreateNamedPipe  OK   object=\Device\NamedPipe\Sessions\1\AppContainerNamedObjects\<container SID>\mxcrepro-70bff990
mxcrepro-70bff990  WaitNamedPipe    FAIL err=2
mxcrepro-70bff990  CreateFile       OK   object=\Device\NamedPipe\Sessions\1\AppContainerNamedObjects\<container SID>\mxcrepro-70bff990
LOCAL\mxcrepro-70bff990  CreateNamedPipe  OK   object=\Device\NamedPipe\Sessions\1\AppContainerNamedObjects\<container SID>\mxcrepro-70bff990
LOCAL\mxcrepro-70bff990  WaitNamedPipe    OK
LOCAL\mxcrepro-70bff990  CreateFile       OK   object=\Device\NamedPipe\Sessions\1\AppContainerNamedObjects\<container SID>\mxcrepro-70bff990
```

- `CreateNamedPipe` and `CreateFile` both redirect a plain name into the container's namespace.
- `WaitNamedPipe` doesn't: `ERROR_FILE_NOT_FOUND` for a pipe that exists and has a free instance.
- With `LOCAL\` all three agree.
- On the host all six calls succeed (object `\Device\NamedPipe\<name>`).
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

Measured, same script (`pipe-dotnet.ps1`: create a server, `Connect(3000)` from the same process):

| client runtime | plain name, in container | `LOCAL\` name, in container | plain name, on host |
| --- | --- | --- | --- |
| Windows PowerShell 5.1 (.NET Framework 4.8.1) | `TimeoutException` after 3077 ms | OK, 0 ms | OK, 32 ms |
| PowerShell 7.6 (.NET 10.0.16) | OK, 10 ms | OK, 0 ms | OK, 10 ms |

The `pipe.ps1` in the issue body runs under Windows PowerShell 5.1, so it exercises the .NET Framework path. The `dotnet build` failure in the issue (fast `Build FAILED`, 0 errors) is on .NET, whose client gets past this for a free pipe instance. It may involve the `ERROR_PIPE_BUSY` → `WaitNamedPipe` path or something else; we didn't test it. dotnet/msbuild#15044 reports "Access to the path is denied" there.

**Impact on .NET Framework tools** (seen through our own MXC-based launcher, MXC SDK 1.1.0/1.2.0, not re-run under bare `wxc-exec`)
- `MSBuild.exe x.sln /m` (C++ solution; VS 2022 17.1 and VS 2026 Build Tools 18.12) hangs indefinitely rather than failing: still running after 330 s. With `MSBUILDDEBUGCOMM=1` the trace shows `Failed to connect to pipe MSBuild<pid>. The operation has timed out.` every 30 s, and a new worker node is started each time. C++ projects can't use `dotnet build` (`MSB4278`), so `/m:1` is the only workaround.
- `devenv.com x.sln /Build` (VS 2022 17.1) hangs at the first C++ project: devenv always requests an out-of-process MSBuild node (node 2), even with "maximum number of parallel project builds" set to 1, and each connect times out the same way.
- Probably also VS ServiceHub ("Global Hub Client Package failed to load", slow start). Inferred from the symptom, not traced.

**Suggested fix:** resolve `WaitNamedPipe` names the same way `CreateFile` already does inside the container.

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

`pipe-win32.ps1`: (paste `repro/pipe-win32.ps1`). Its first line creates the AppContainer temp folder, which `Add-Type` needs and MXC doesn't create.

</details>
