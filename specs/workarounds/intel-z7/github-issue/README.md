# mxc#1732 comment — draft and repro

Draft comment for [microsoft/mxc#1732](https://github.com/microsoft/mxc/issues/1732) (`cl /Zi /FS` → C1902), plus a repro that needs only MXC's `wxc-exec.exe` and an MSVC install. The bug it reports is the gap the [`intel-z7`](../spec.md) workaround routes around. Not posted yet.

Moved here from [mxc-pipe-report](../../../mxc-pipe-report/README.md), which keeps the channel decision (no MSRC report) and the host-pipe probe.

Terms:
- Process container: MXC's `containment: process` backend, an AppContainer (Windows' per-app sandbox with its own object namespace) plus MXC policy.
- `captureDenials` `mode: allow`: MXC audit mode; every otherwise-denied access is allowed and logged.
- `mspdbsrv`: MSVC's PDB server; `cl /FS` sends PDB writes to it over `ncalrpc` (local RPC over ALPC ports).
- Calls-in counter: the server's count of RPC calls received (`RpcMgmtInqStats`); `rpc-probe.ps1 -Mode stats` reads it.

## Findings — status

Measured on one machine: Windows 11 Pro N 26H2, build 26300.10248; MXC v1.2.0 (`wxc-exec` 1.2.0+d666552e = the v1.2.0 tag); VS 2022 17.1.6 / MSVC 14.31 and VS 2026 Build Tools 18.12.1 / MSVC 14.52.

| claim | status | evidence |
| --- | --- | --- |
| in container, `cl /Zi /FS` and `/Zi /MP2` → C1902; `/Zi`, `/Z7 /MP2`, `/Z7 /FS` work; all work on host | measured, both MSVC versions | `output/cl-fs.txt`, `output/run-all-vs2026.txt` |
| C1902 comes after about a minute (61 s for `/Zi /FS`) | measured once, ad hoc | — |
| plain `/Zi` starts no `mspdbsrv` on the host | measured ad hoc | — |
| `cl` spawns `mspdbsrv.exe -start -spawn` in the container; it outlives `cl`'s failure until `wxc-exec` exits | measured ad hoc, polled from the host | — |
| endpoint suffix is the logon session ID | `%016I64X` format string in `mspdb140.dll`; value matched `TokenStatistics.AuthenticationId` once | `output/rpc-mspdbsrv.txt` |
| `mspdbsrv` endpoint lands in the container's `RPC Control`; generic client in the container reaches it (unauthenticated and NTLM) | measured | `output/rpc-mspdbsrv.txt`, `output/rpc-generic.txt` |
| `cl` makes 0 calls to the container's `mspdbsrv` (27 on host) | measured | `output/cl-fs-log.txt` |
| with only a host `mspdbsrv` up, container `cl` uses it in `allow` mode, not in `block`; in `block` it starts no server of its own | measured | `output/cl-fs-hostserver.txt` |
| with a host and a container `mspdbsrv` up, `allow` mode: C1902, neither server gets a call | measured | `output/cl-fs-both.txt` |
| `cl`'s lookup prefers the container's endpoint, falls back to the global one | inferred from the two rows above | — |
| `captureDenials` doesn't record ALPC/RPC port access | measured: `allow` vs `block` flips the outcome, no log names an RPC/ALPC/pipe/`mspdb` object | `output/cl-fs-hostserver.txt` (log summaries; logs not committed: they hold the user SID) |
| why `cl` and a container `mspdbsrv` don't talk | unknown; candidates from imports only (`mspdbsrv`: `RpcImpersonateClient`, `EqualSid`, …; `mspdb140`: `LookupAccountSidW`, …) | `dumpbin /imports` |
| `ui.disable: false` needed by `cl` itself, not only by PowerShell | measured | `output/manual-steps.txt` |
| `enumeratePaths` isn't needed for `cmd` / `vcvars64.bat` / `cl` | measured ad hoc; repro policy now omits it | `output/policy-msvc.json` |
| same C1902 in a plain AppContainer | not tested | — |
| MSBuild `UseMultiToolTask=true` adds `/FS` for `/Zi` / `/ZI` | read in VS 17.1's `Microsoft.CppCommon.targets` (`ForceSynchronousPDBWrites`) | — |
| MSBuild `UseMultiToolTask=true`, `CL=/MP` + `_CL_=/Z7` | measured through our own launcher, not bare `wxc-exec` | [analysis](../../vs-cpp-build/analysis.md) |

Corrections to the [source analysis](../../vs-cpp-build/analysis.md) (section "PDB server"):
- Its "`cl`'s client looks elsewhere (inferred)" is wrong as stated. With both servers up, `cl` calls neither. The lookup most likely finds the container's endpoint, and the exchange with that server fails.
- Its "same shape as the pipes" holds only in outcome. A generic `ncalrpc` client in the container does find the container's endpoint, so the miss is specific to `mspdb140.dll` / `mspdbsrv.exe`, not to RPC in general.

Corrections to earlier drafts of the comment:
- `mspdb140.dll` imports no event APIs (only `CreateMutexW`); our probe doesn't call `RpcStringBindingComposeW`.
- "`cl` resolves the endpoint in the global `\RPC Control`" was an inference that `cl-fs-both` contradicts.
- `enumeratePaths` isn't needed; `ui.disable: false` is, for `cl` too.

## Files

`repro/` — copy to a path without spaces (e.g. `C:\mxc-pipe-repro`) and run, in Windows PowerShell 5.1, unelevated:

```
powershell -ExecutionPolicy Bypass -File run.ps1 -WxcExec <path>\wxc-exec.exe -VsRoot "C:\Program Files\Microsoft Visual Studio\2022\Community"
```

- `run.ps1` — Role: host side; writes policies to `out\`, runs every case on host and in a container, saves `out\<case>.txt`.
  - Notes: stops running `mspdbsrv.exe`; ~5 min.
- `rpc-probe.ps1` — Role: `ncalrpc` endpoint location, reachability pings, `mspdbsrv` calls-in counter.
- `cl-fs.cmd` — Role: `cl /Zi`, `/Zi /FS`, `/Zi /MP2`, `/Z7 /MP2`, `/Z7 /FS`.
- `cl-fs-log.cmd` — Role: `/Zi /FS` against a running server, calls-in counter before and after.

The policy needs `ui.disable: false`: with `true`, `cl` and `powershell.exe` exit with `0xC0000142` (`STATUS_DLL_INIT_FAILED`; `manual-steps.txt`). MXC 1.2.0 creates the AppContainer temp folder itself; the scripts no longer do.

`output/` — results of one run of `run.ps1` from a fresh copy, VS 2022; `run-all.txt` is its console log. `run-all-vs2026.txt` is the console log of a second fresh copy run with `-VsRoot` = VS 2026 Build Tools. `manual-steps.txt` is the comment's manual steps run literally. Run folders renamed to `C:\mxc-pipe-repro`. Container SIDs (`S-1-15-2-…`, random per launch) are left in.
