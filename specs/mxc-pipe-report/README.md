# MXC named-pipe and PDB-server report — drafts and repro

Drafts for Microsoft, plus a repro that needs only MXC's `wxc-exec.exe`. Nothing here has been filed or posted.

Source analysis: [VS C++ build analysis](../vs-cpp-build/analysis.md) (sections "Named pipes", "PDB server", "devenv.com").

Terms:
- Process container: MXC's `containment: process` backend, an AppContainer (Windows' per-app sandbox with its own object namespace) plus MXC policy.
- Plain AppContainer: one made directly with `CreateAppContainerProfile` + `CreateProcess`, no MXC. Used as a control.
- `captureDenials` `mode: allow`: MXC audit mode; every otherwise-denied access is allowed and logged.
- `mspdbsrv`: MSVC's PDB server; `cl /FS` sends PDB writes to it over `ncalrpc` (local RPC over ALPC ports).

## Channel

⚠️ Security-relevant part goes to MSRC, not a public issue (microsoft/mxc [SECURITY.md](https://github.com/microsoft/mxc/blob/main/SECURITY.md) → [Microsoft SECURITY.md](https://github.com/microsoft/.github/blob/main/SECURITY.md): "Please do not report security vulnerabilities through public GitHub issues"; report at https://msrc.microsoft.com/create-report).

The check asked for came out yes: from inside a container, `WaitNamedPipe` on a plain name reaches host pipes whose DACL denies the container. It reports free / busy / absent and blocks until a host instance frees up (`output/hostpipe.txt`).

| finding | channel | why |
| --- | --- | --- |
| host-pipe probe and wait via `WaitNamedPipe` | MSRC (`msrc-report.md`) | crosses the AppContainer boundary; SECURITY.md rule |
| `WaitNamedPipe` misses the container's own pipes → .NET Framework clients, MSBuild `/m`, devenv hang | comment on [mxc#1706](https://github.com/microsoft/mxc/issues/1706) (`issue-1706-comment.md`) | already reported publicly; we add root cause, .NET Framework vs .NET split, impact |
| `cl /FS` C1902: `cl` never reaches the container's `mspdbsrv` | comment on [mxc#1732](https://github.com/microsoft/mxc/issues/1732) (`issue-1732-comment.md`) | already reported publicly with no diagnosis; issue asks for exactly these details |

Not Feedback Hub: low triage visibility. The functional bugs are in MXC's redirect layer (a plain AppContainer refuses plain-name pipes outright), and the MXC team triages its GitHub issues. New issues aren't needed: both are duplicates of open ones.

Expected MSRC outcome (inference, not known): low severity, maybe "by design". The same probe works from a plain AppContainer, and host pipe names are already listable from inside (`\\.\pipe\` listing returns all host pipes). The new information is only free/busy state and a wake-up signal.

Posting order:
1. Submit `msrc-report.md` with `repro/` and the named outputs attached.
2. Post `issue-1732-comment.md` any time; it contains no MSRC material.
3. Post `issue-1706-comment.md` after MSRC has answered (SECURITY.md promises a first response within 24 h). The report asks them to object if they'd rather we wait. The comment omits host-pipe material, but its root cause ("`WaitNamedPipe` isn't redirected") implies the global lookup.

Tradeoff in step 3: waiting costs maintainers the root cause for a day or so, while the symptom is public already. Posting at once risks pre-empting MSRC on a finding that is probably low severity. Waiting follows the rule you set.

## Findings — status

Measured on one machine: Windows 11 Pro N 26H2, build 26300.9974; MXC v1.2.0 (`wxc-exec` 1.2.0+d666552e = the v1.2.0 tag); VS 2022 17.1.6 / MSVC 14.31; .NET Framework 4.8.1; .NET 10.0.16.

| claim | status | evidence |
| --- | --- | --- |
| in container, plain-name `CreateNamedPipe` and `CreateFile` resolve to the container namespace; `WaitNamedPipe` → `ERROR_FILE_NOT_FOUND` | measured | `output/pipe-win32.txt` |
| same under `captureDenials` `allow` → not an access denial | measured | `output/pipe-win32-allow.txt` |
| plain AppContainer refuses plain-name `CreateNamedPipe` (err 5) → the redirect is MXC's | measured | `output/appcontainer-plain.txt` |
| .NET Framework `NamedPipeClientStream.Connect` calls `WaitNamedPipe` before `CreateFile`, loops on file-not-found | read in source | [referencesource Pipe.cs](https://github.com/microsoft/referencesource/blob/b31308b03e8bd5bf779fb80fda71f31eb959fe0b/System.Core/System/IO/Pipes/Pipe.cs#L1187-L1192) |
| .NET Framework client times out in container; .NET 10 client connects (it calls `CreateFile` first) | measured | `output/pipe-dotnet.txt`, `output/pipe-dotnet-core.txt`, [runtime source](https://github.com/dotnet/runtime/blob/ddbb71229ce0fac35d2bc4b2ce519b99d52c53fa/src/libraries/System.IO.Pipes/src/System/IO/Pipes/NamedPipeClientStream.Windows.cs#L113-L136) |
| MSBuild's node client calls `NamedPipeClientStream.Connect(timeout)` | read in source (MSBuild `main`, not the 17.1 tag) | [NodeProviderOutOfProcBase.cs](https://github.com/dotnet/msbuild/blob/a0a69c872f71bf40bfc2018f140d59de2edb672d/src/Build/BackEnd/Components/Communications/NodeProviderOutOfProcBase.cs#L958-L960) |
| `MSBuild.exe /m` and `devenv.com` C++ builds hang | measured through our own launcher, not bare `wxc-exec`; MXC SDK 1.1.0 or 1.2.0 | analysis |
| ServiceHub failure has the same cause | inferred, not traced | analysis |
| container `WaitNamedPipe` probes host pipes (free/busy/absent) and waits on them, regardless of DACL | measured, MXC and plain AppContainer | `output/hostpipe.txt`, `output/appcontainer-plain.txt` |
| host pipe names listable from inside | measured | same |
| `cl /Zi /FS` → C1902 in container; plain `/Zi` works | measured | `output/cl-fs.txt` |
| `mspdbsrv` endpoint lands in the container's `RPC Control`; generic client in the container reaches it (unauthenticated and NTLM) | measured | `output/rpc-mspdbsrv.txt`, `output/rpc-generic.txt` |
| `cl` makes 0 calls to the container's `mspdbsrv` (27 on host) | measured | `output/cl-fs-log.txt` |
| with a host `mspdbsrv` up, container `cl` uses it in `allow` mode (+27 calls), not in `block` | measured | `output/cl-fs-hostserver.txt` |
| why `mspdb140.dll` resolves globally when a generic client doesn't | unknown | — |
| same C1902 in a plain AppContainer | not tested | — |
| `captureDenials` doesn't record ALPC/RPC port access | inferred: no entry even in the run that used a host RPC port | `cl-fs-hostserver` run's denial log (not committed) |
| #1706's `dotnet build` failure (.NET) | not investigated; different client path | — |

Corrections to the source analysis:
- Its "`cl`'s client looks elsewhere (inferred)" is now measured.
- Its "same shape as the pipes" holds only in outcome. A generic `ncalrpc` client in the container does find the container's endpoint, so the miss is specific to `mspdb140.dll`'s client, not to RPC in general.
- Its ".NET Framework calls `WaitNamedPipe` first" is now read in source. Modern .NET doesn't.

## Files

`repro/` — copy to a path without spaces (e.g. `C:\mxc-pipe-repro`) and run `run.ps1`:

```
powershell -ExecutionPolicy Bypass -File run.ps1 -WxcExec <path>\wxc-exec.exe -VsRoot "C:\Program Files\Microsoft Visual Studio\2022\Community"
powershell -ExecutionPolicy Bypass -File appcontainer-plain.ps1
```

- `run.ps1` — Role: host side; writes policies to `out\`, runs every case on host and in a container, saves `out\<case>.txt`.
  - Notes: `-VsRoot` optional (MSVC cases); MSVC cases kill running `mspdbsrv.exe`; ~5 min.
- `appcontainer-plain.ps1` — Role: no-MXC control; runs `pipe-win32.ps1` and `hostpipe-client.ps1` in a plain AppContainer.
- `pipe-win32.ps1` — Role: create / `WaitNamedPipe` / `CreateFile` on plain and `LOCAL\` names, with kernel object names.
- `pipe-dotnet.ps1` — Role: `NamedPipeClientStream.Connect` to own pipe; run under Windows PowerShell (.NET Framework) and pwsh (.NET).
- `hostpipe-client.ps1` — Role: container side of the host-pipe probe; `WaitNamedPipe`, `CreateFile`, `\\.\pipe\` listing, wait demo, name collisions.
- `rpc-probe.ps1` — Role: `ncalrpc` endpoint location, reachability pings, `mspdbsrv` call counter.
- `cl-fs.cmd`, `cl-fs-log.cmd` — Role: `cl /Zi` vs `/Zi /FS`; `/FS` against a running server with call counts.

All scripts need the container to create its AppContainer temp folder first (MXC doesn't; `Add-Type` needs it), and the policy needs `ui.disable: false` (else `powershell.exe` fails with `STATUS_DLL_INIT_FAILED`).

`output/` — results of the final runs. `run-all.txt` is one full `run.ps1` console log. Exceptions, run separately with the same code: `pipe-dotnet-core.txt` (added to `run.ps1` after that run), `cl-fs-hostserver.txt` (case re-run after adding its first step), `appcontainer-plain.txt`.

Scrubbed: no user name, user SID, home paths, company or project names in drafts, scripts or outputs. Container SIDs (`S-1-15-2-…`, random per launch) are left in raw outputs.
