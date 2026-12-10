# mxc#1732 comment — draft and repro

Draft comment for [microsoft/mxc#1732](https://github.com/microsoft/mxc/issues/1732) (`cl /Zi /FS` → C1902), plus a repro that needs only MXC's `wxc-exec.exe` and an MSVC install. The bug it reports is the gap the [`intel-z7`](../spec.md) workaround routes around. Not posted yet.

Moved here from [mxc-pipe-report](../../../mxc-pipe-report/README.md), which keeps the channel decision (no MSRC report) and the host-pipe probe.

Terms:
- Process container: MXC's `containment: process` backend, an AppContainer (Windows' per-app sandbox with its own object namespace) plus MXC policy.
- `captureDenials` `mode: allow`: MXC audit mode; every otherwise-denied access is allowed and logged.
- `mspdbsrv`: MSVC's PDB server; `cl /FS` sends PDB writes to it over `ncalrpc` (local RPC over ALPC ports).

## Findings — status

Measured on one machine: Windows 11 Pro N 26H2, build 26300.9974; MXC v1.2.0 (`wxc-exec` 1.2.0+d666552e = the v1.2.0 tag); VS 2022 17.1.6 / MSVC 14.31.

| claim | status | evidence |
| --- | --- | --- |
| `cl /Zi /FS` → C1902 in container; plain `/Zi` works | measured | `output/cl-fs.txt` |
| `mspdbsrv` endpoint lands in the container's `RPC Control`; generic client in the container reaches it (unauthenticated and NTLM) | measured | `output/rpc-mspdbsrv.txt`, `output/rpc-generic.txt` |
| `cl` makes 0 calls to the container's `mspdbsrv` (27 on host) | measured | `output/cl-fs-log.txt` |
| with a host `mspdbsrv` up, container `cl` uses it in `allow` mode (+27 calls), not in `block` | measured | `output/cl-fs-hostserver.txt` |
| why `mspdb140.dll` resolves globally when a generic client doesn't | unknown | — |
| same C1902 in a plain AppContainer | not tested | — |
| `captureDenials` doesn't record ALPC/RPC port access | inferred: no entry even in the run that used a host RPC port | `cl-fs-hostserver` run's denial log (not committed) |

Corrections to the [source analysis](../../vs-cpp-build/analysis.md) (section "PDB server"):
- Its "`cl`'s client looks elsewhere (inferred)" is now measured.
- Its "same shape as the pipes" holds only in outcome. A generic `ncalrpc` client in the container does find the container's endpoint, so the miss is specific to `mspdb140.dll`'s client, not to RPC in general.

## Files

`repro/` — copy to a path without spaces (e.g. `C:\mxc-pipe-repro`) and run, in Windows PowerShell 5.1, unelevated:

```
powershell -ExecutionPolicy Bypass -File run.ps1 -WxcExec <path>\wxc-exec.exe -VsRoot "C:\Program Files\Microsoft Visual Studio\2022\Community"
```

- `run.ps1` — Role: host side; writes policies to `out\`, runs every case on host and in a container, saves `out\<case>.txt`.
  - Notes: kills running `mspdbsrv.exe`.
- `rpc-probe.ps1` — Role: `ncalrpc` endpoint location, reachability pings, `mspdbsrv` call counter.
- `cl-fs.cmd`, `cl-fs-log.cmd` — Role: `cl /Zi` vs `/Zi /FS`; `/FS` against a running server with call counts.

Scripts need the container to create its AppContainer temp folder first (MXC doesn't; `Add-Type` needs it), and the policy needs `ui.disable: false` (else `powershell.exe` fails with `STATUS_DLL_INIT_FAILED`).

`output/` — results of the runs moved from mxc-pipe-report; the full console log of that run stays there as `run-all.txt`. Container SIDs (`S-1-15-2-…`, random per launch) are left in.
