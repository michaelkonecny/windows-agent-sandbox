# mxc#1706 comment — draft and repro

Draft comment for [microsoft/mxc#1706](https://github.com/microsoft/mxc/issues/1706), plus a repro that needs only MXC's `wxc-exec.exe`. The bugs it reports are the gaps the [`wait-named-pipe`](../spec.md) and [`find-named-pipe`](../../find-named-pipe/spec.md) workarounds cover. Not posted yet.

Moved here from [mxc-pipe-report](../../../mxc-pipe-report/README.md), which keeps the channel decision (no MSRC report), the `cl /FS` comment and the host-pipe probe.

Terms:
- Process container: MXC's `containment: process` backend, an AppContainer (Windows' per-app sandbox with its own object namespace) plus MXC policy.
- Plain AppContainer: one made directly with `CreateAppContainerProfile` + `CreateProcess`, no MXC. Used as a control.
- `captureDenials` `mode: allow`: MXC audit mode; every otherwise-denied access is allowed and logged.
- MSBuild's node DACL: the access list MSBuild puts on its worker-node pipes — one allow entry, the token owner, `ReadWrite`.

## Findings — status

Measured on one machine: Windows 11 Pro N 26H2, build 26300.10248; MXC v1.2.0 (`wxc-exec` 1.2.0+d666552e = the v1.2.0 tag); .NET Framework 4.8.1; .NET 10.0.16.

| claim | status | evidence |
| --- | --- | --- |
| in container, plain-name `CreateNamedPipe` and `CreateFile` resolve to the container namespace; `WaitNamedPipe` → `ERROR_FILE_NOT_FOUND` | measured | `output/pipe-win32.txt` |
| same under `captureDenials` `allow` → not an access denial | measured | `output/pipe-win32-allow.txt` |
| plain AppContainer refuses plain-name `CreateNamedPipe` (err 5) → the redirect is MXC's | measured | `output/appcontainer-plain.txt` |
| in container, `Directory.GetFiles(@"\\.\pipe\", name)` finds 0 for the container's own pipe; the full listing shows it as `Sessions\1\AppContainerNamedObjects\<SID>\<name>` | measured | `output/pipe-win32.txt` |
| VS ServiceHub's client searches for its controller pipe that way, so devenv's ServiceHub packages fail | measured through our own launcher, not bare `wxc-exec` | [`find-named-pipe`](../../find-named-pipe/spec.md), [results](../../vs-cpp-build/experiment-pipe-hook/results.md) |
| .NET Framework `NamedPipeClientStream.Connect` calls `WaitNamedPipe` before `CreateFile`, loops on file-not-found | read in source | [referencesource Pipe.cs](https://github.com/microsoft/referencesource/blob/b31308b03e8bd5bf779fb80fda71f31eb959fe0b/System.Core/System/IO/Pipes/Pipe.cs#L1187-L1192) |
| .NET Framework client times out in container; .NET 10 client connects (it calls `CreateFile` first) | measured | `output/pipe-dotnet.txt`, `output/pipe-dotnet-core.txt`, [runtime source](https://github.com/dotnet/runtime/blob/ddbb71229ce0fac35d2bc4b2ce519b99d52c53fa/src/libraries/System.IO.Pipes/src/System/IO/Pipes/NamedPipeClientStream.Windows.cs#L113-L136) |
| MSBuild's node client calls `NamedPipeClientStream.Connect(timeout)` | read in source (MSBuild `main`, not the 17.1 tag) | [NodeProviderOutOfProcBase.cs](https://github.com/dotnet/msbuild/blob/a0a69c872f71bf40bfc2018f140d59de2edb672d/src/Build/BackEnd/Components/Communications/NodeProviderOutOfProcBase.cs#L958-L960) |
| MSBuild's node server grants only the token owner | read in source (MSBuild `main`) | [NodeEndpointOutOfProcBase.cs](https://github.com/dotnet/msbuild/blob/d6f18e4cf3fcd24aa70b59d4d5782ff6fbdb17d3/src/Framework/BackEnd/NodeEndpointOutOfProcBase.cs#L236-L246) |
| with MSBuild's node DACL, a same-process client gets `UnauthorizedAccessException` in the container — .NET Framework with `LOCAL\`, .NET 10 with either name; host connects | measured | `output/pipe-dotnet.txt`, `output/pipe-dotnet-core.txt` |
| same denial in a plain AppContainer → Windows' AppContainer access check, not MXC | measured | `output/appcontainer-plain.txt` |
| `MSBuild.exe /m` and `devenv.com` C++ builds hang | measured through our own launcher, not bare `wxc-exec`; MXC SDK 1.1.0 or 1.2.0 | [analysis](../../vs-cpp-build/analysis.md) |
| with the wait fixed (hook), `msbuild /m` is denied at the node DACL | measured through our own launcher | [results](../../vs-cpp-build/experiment-pipe-hook/results.md) |
| #1706's `dotnet build` failure and dotnet/msbuild#15044 (`Access to the path is denied`) are the node-DACL denial | inferred: matching message, .NET client passes the wait; `dotnet build` not run | — |

Corrections to the [source analysis](../../vs-cpp-build/analysis.md):
- Its ".NET Framework calls `WaitNamedPipe` first" is now read in source. Modern .NET doesn't.

## Files

`repro/` — copy to a path without spaces (e.g. `C:\mxc-pipe-repro`) and run, in Windows PowerShell 5.1, unelevated:

```
powershell -ExecutionPolicy Bypass -File run.ps1 -WxcExec <path>\wxc-exec.exe
powershell -ExecutionPolicy Bypass -File appcontainer-plain.ps1
```

- `run.ps1` — Role: host side; writes policies to `out\`, runs every case on host and in a container, saves `out\<case>.txt`.
  - Notes: ~20 s; the .NET case needs `pwsh` on `PATH`, else skipped.
- `appcontainer-plain.ps1` — Role: no-MXC control; runs `pipe-win32.ps1` and `pipe-dotnet.ps1` in a plain AppContainer.
- `pipe-win32.ps1` — Role: create / `WaitNamedPipe` / `CreateFile` on plain and `LOCAL\` names, with kernel object names; by-name search for the plain name.
- `pipe-dotnet.ps1` — Role: `NamedPipeClientStream.Connect` to own pipe, default and MSBuild's node DACL; run under Windows PowerShell (.NET Framework) and pwsh (.NET).

Scripts need the container to create its AppContainer temp folder first (MXC doesn't; `Add-Type` needs it), and the policy needs `ui.disable: false` (else `powershell.exe` fails with `STATUS_DLL_INIT_FAILED`).

`output/` — results of one run of each script; `run-all.txt` is `run.ps1`'s console log. Run folder renamed to `C:\mxc-pipe-repro` in outputs and policies. Container SIDs (`S-1-15-2-…`, random per launch) are left in.
