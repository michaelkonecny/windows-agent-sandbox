# MXC named-pipe and PDB-server report — channel decision and host-pipe repro

Where to report the MXC pipe and PDB-server findings, plus the host-pipe probe (not reported). Repro needs only MXC's `wxc-exec.exe`. Nothing here has been filed or posted.

Moved out, each with its repro and findings:
- mxc#1706 comment → [wait-named-pipe/github-issue](../workarounds/wait-named-pipe/github-issue/README.md).
- mxc#1732 comment → [intel-z7/github-issue](../workarounds/intel-z7/github-issue/README.md).

Source analysis: [VS C++ build analysis](../workarounds/vs-cpp-build/analysis.md) (section "Named pipes").

Terms:
- Process container: MXC's `containment: process` backend, an AppContainer (Windows' per-app sandbox with its own object namespace) plus MXC policy.
- Plain AppContainer: one made directly with `CreateAppContainerProfile` + `CreateProcess`, no MXC. Used as a control.
- `captureDenials` `mode: allow`: MXC audit mode; every otherwise-denied access is allowed and logged.

## Channel

The check asked for came out yes: from inside a container, `WaitNamedPipe` on a plain name reaches host pipes whose DACL denies the container. It reports free / busy / absent and blocks until a host instance frees up (`output/hostpipe.txt`).

| finding | channel | why |
| --- | --- | --- |
| host-pipe probe and wait via `WaitNamedPipe` | none — not reported | low value: names already listable, only free/busy state and a wake-up signal are new, no access to data; same in a plain AppContainer |
| `WaitNamedPipe` misses the container's own pipes → .NET Framework clients, MSBuild `/m`, devenv hang | comment on [mxc#1706](https://github.com/microsoft/mxc/issues/1706) ([draft](../workarounds/wait-named-pipe/github-issue/issue-1706-comment.md)) | already reported publicly; we add root cause, .NET Framework vs .NET split, impact |
| `cl /FS` C1902: `cl` never reaches the container's `mspdbsrv` | comment on [mxc#1732](https://github.com/microsoft/mxc/issues/1732) ([draft](../workarounds/intel-z7/github-issue/issue-1732-comment.md)) | already reported publicly with no diagnosis; issue asks for exactly these details |

Not Feedback Hub: low triage visibility. The functional bugs are in MXC's redirect layer (a plain AppContainer refuses plain-name pipes outright), and the MXC team triages its GitHub issues. New issues aren't needed: both are duplicates of open ones.

Decided not to file the host-pipe finding with MSRC. Known cost: microsoft/mxc [SECURITY.md](https://github.com/microsoft/mxc/blob/main/SECURITY.md) → [Microsoft SECURITY.md](https://github.com/microsoft/.github/blob/main/SECURITY.md) asks that security issues go to MSRC, not public GitHub issues. The #1706 comment's root cause ("`WaitNamedPipe` isn't redirected") implies the global lookup, so posting it discloses the host-pipe probe implicitly. Accepted for a finding we judge low severity.

Posting order: none needed. Post both comments any time. Keep host-pipe material (pipes created outside the container, `output/hostpipe.txt`, `hostpipe-client.ps1`) out of both.

## Findings — status

Measured on one machine: Windows 11 Pro N 26H2, build 26300.9974; MXC v1.2.0 (`wxc-exec` 1.2.0+d666552e = the v1.2.0 tag). The findings for #1706 and #1732 are in their `github-issue` folders, linked above.

| claim | status | evidence |
| --- | --- | --- |
| container `WaitNamedPipe` probes host pipes (free/busy/absent) and waits on them, regardless of DACL | measured, MXC and plain AppContainer | `output/hostpipe.txt`, `output/appcontainer-plain.txt` |
| host pipe names listable from inside | measured | same |

## Files

`repro/` — copy to a path without spaces (e.g. `C:\mxc-pipe-repro`) and run `run.ps1`:

```
powershell -ExecutionPolicy Bypass -File run.ps1 -WxcExec <path>\wxc-exec.exe
powershell -ExecutionPolicy Bypass -File appcontainer-plain.ps1
```

- `run.ps1` — Role: host side; writes the policy to `out\`, creates host pipes, runs `hostpipe-client.ps1` in a container, saves `out\hostpipe.txt`.
- `appcontainer-plain.ps1` — Role: no-MXC control; runs `hostpipe-client.ps1` in a plain AppContainer.
- `hostpipe-client.ps1` — Role: container side of the host-pipe probe; `WaitNamedPipe`, `CreateFile`, `\\.\pipe\` listing, wait demo, name collisions.

All scripts need the container to create its AppContainer temp folder first (MXC doesn't; `Add-Type` needs it), and the policy needs `ui.disable: false` (else `powershell.exe` fails with `STATUS_DLL_INIT_FAILED`).

`output/` — results of the final runs. `run-all.txt` is one full `run.ps1` console log, from before the #1706 and #1732 cases moved out (only its `hostpipe` section is still this folder's). Exception, run separately with the same code: `appcontainer-plain.txt` (pipe-win32 section dropped when that case moved).

Scrubbed: no user name, user SID, home paths, company or project names in drafts, scripts or outputs. Container SIDs (`S-1-15-2-…`, random per launch) are left in raw outputs.
