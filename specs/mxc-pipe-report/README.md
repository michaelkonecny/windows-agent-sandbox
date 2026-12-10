# MXC named-pipe and PDB-server report — drafts and repro

Drafts for Microsoft, plus a repro that needs only MXC's `wxc-exec.exe`. Nothing here has been filed or posted.

The mxc#1706 comment, its repro and its findings moved to [wait-named-pipe/github-issue](../workarounds/wait-named-pipe/github-issue/README.md).

Source analysis: [VS C++ build analysis](../workarounds/vs-cpp-build/analysis.md) (sections "Named pipes", "PDB server", "devenv.com").

Terms:
- Process container: MXC's `containment: process` backend, an AppContainer (Windows' per-app sandbox with its own object namespace) plus MXC policy.
- Plain AppContainer: one made directly with `CreateAppContainerProfile` + `CreateProcess`, no MXC. Used as a control.
- `captureDenials` `mode: allow`: MXC audit mode; every otherwise-denied access is allowed and logged.
- `mspdbsrv`: MSVC's PDB server; `cl /FS` sends PDB writes to it over `ncalrpc` (local RPC over ALPC ports).

## Channel

The check asked for came out yes: from inside a container, `WaitNamedPipe` on a plain name reaches host pipes whose DACL denies the container. It reports free / busy / absent and blocks until a host instance frees up (`output/hostpipe.txt`).

| finding | channel | why |
| --- | --- | --- |
| host-pipe probe and wait via `WaitNamedPipe` | none — not reported | low value: names already listable, only free/busy state and a wake-up signal are new, no access to data; same in a plain AppContainer |
| `WaitNamedPipe` misses the container's own pipes → .NET Framework clients, MSBuild `/m`, devenv hang | comment on [mxc#1706](https://github.com/microsoft/mxc/issues/1706) ([draft](../workarounds/wait-named-pipe/github-issue/issue-1706-comment.md)) | already reported publicly; we add root cause, .NET Framework vs .NET split, impact |
| `cl /FS` C1902: `cl` never reaches the container's `mspdbsrv` | comment on [mxc#1732](https://github.com/microsoft/mxc/issues/1732) (`issue-1732-comment.md`) | already reported publicly with no diagnosis; issue asks for exactly these details |

Not Feedback Hub: low triage visibility. The functional bugs are in MXC's redirect layer (a plain AppContainer refuses plain-name pipes outright), and the MXC team triages its GitHub issues. New issues aren't needed: both are duplicates of open ones.

Decided not to file the host-pipe finding with MSRC. Known cost: microsoft/mxc [SECURITY.md](https://github.com/microsoft/mxc/blob/main/SECURITY.md) → [Microsoft SECURITY.md](https://github.com/microsoft/.github/blob/main/SECURITY.md) asks that security issues go to MSRC, not public GitHub issues. The #1706 comment's root cause ("`WaitNamedPipe` isn't redirected") implies the global lookup, so posting it discloses the host-pipe probe implicitly. Accepted for a finding we judge low severity.

Posting order: none needed. Post both comments any time. Keep host-pipe material (pipes created outside the container, `output/hostpipe.txt`, `hostpipe-client.ps1`) out of both.

## Findings — status

Measured on one machine: Windows 11 Pro N 26H2, build 26300.9974; MXC v1.2.0 (`wxc-exec` 1.2.0+d666552e = the v1.2.0 tag); VS 2022 17.1.6 / MSVC 14.31. The pipe findings for #1706 are in [wait-named-pipe/github-issue](../workarounds/wait-named-pipe/github-issue/README.md).

| claim | status | evidence |
| --- | --- | --- |
| container `WaitNamedPipe` probes host pipes (free/busy/absent) and waits on them, regardless of DACL | measured, MXC and plain AppContainer | `output/hostpipe.txt`, `output/appcontainer-plain.txt` |
| host pipe names listable from inside | measured | same |
| `cl /Zi /FS` → C1902 in container; plain `/Zi` works | measured | `output/cl-fs.txt` |
| `mspdbsrv` endpoint lands in the container's `RPC Control`; generic client in the container reaches it (unauthenticated and NTLM) | measured | `output/rpc-mspdbsrv.txt`, `output/rpc-generic.txt` |
| `cl` makes 0 calls to the container's `mspdbsrv` (27 on host) | measured | `output/cl-fs-log.txt` |
| with a host `mspdbsrv` up, container `cl` uses it in `allow` mode (+27 calls), not in `block` | measured | `output/cl-fs-hostserver.txt` |
| why `mspdb140.dll` resolves globally when a generic client doesn't | unknown | — |
| same C1902 in a plain AppContainer | not tested | — |
| `captureDenials` doesn't record ALPC/RPC port access | inferred: no entry even in the run that used a host RPC port | `cl-fs-hostserver` run's denial log (not committed) |

Corrections to the source analysis:
- Its "`cl`'s client looks elsewhere (inferred)" is now measured.
- Its "same shape as the pipes" holds only in outcome. A generic `ncalrpc` client in the container does find the container's endpoint, so the miss is specific to `mspdb140.dll`'s client, not to RPC in general.

## Files

`repro/` — copy to a path without spaces (e.g. `C:\mxc-pipe-repro`) and run `run.ps1`:

```
powershell -ExecutionPolicy Bypass -File run.ps1 -WxcExec <path>\wxc-exec.exe -VsRoot "C:\Program Files\Microsoft Visual Studio\2022\Community"
powershell -ExecutionPolicy Bypass -File appcontainer-plain.ps1
```

- `run.ps1` — Role: host side; writes policies to `out\`, runs the host-pipe, RPC and MSVC cases on host and in a container, saves `out\<case>.txt`.
  - Notes: `-VsRoot` optional (MSVC cases); MSVC cases kill running `mspdbsrv.exe`; ~5 min.
- `appcontainer-plain.ps1` — Role: no-MXC control; runs `hostpipe-client.ps1` in a plain AppContainer.
- `hostpipe-client.ps1` — Role: container side of the host-pipe probe; `WaitNamedPipe`, `CreateFile`, `\\.\pipe\` listing, wait demo, name collisions.
- `rpc-probe.ps1` — Role: `ncalrpc` endpoint location, reachability pings, `mspdbsrv` call counter.
- `cl-fs.cmd`, `cl-fs-log.cmd` — Role: `cl /Zi` vs `/Zi /FS`; `/FS` against a running server with call counts.

All scripts need the container to create its AppContainer temp folder first (MXC doesn't; `Add-Type` needs it), and the policy needs `ui.disable: false` (else `powershell.exe` fails with `STATUS_DLL_INIT_FAILED`).

`output/` — results of the final runs. `run-all.txt` is one full `run.ps1` console log, from before the pipe cases moved out (its first four sections). Exceptions, run separately with the same code: `cl-fs-hostserver.txt` (case re-run after adding its first step), `appcontainer-plain.txt` (pipe-win32 section dropped when that case moved).

Scrubbed: no user name, user SID, home paths, company or project names in drafts, scripts or outputs. Container SIDs (`S-1-15-2-…`, random per launch) are left in raw outputs.
