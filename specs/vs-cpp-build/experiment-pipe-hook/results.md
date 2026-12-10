# Pipe hook — Results

Design and answer criteria: `experiment.md`.
Last updated: 2026-12-09

## Runs

Run root: `C:\Users\michael\code\experiments_output\experiment-pipe-hook\` — run dirs below are relative to it.
Ledger: `ledger.csv` in the run root.

| run dir | arm | settings that varied | outcome | artifacts kept |
| --- | --- | --- | --- | --- |
| `baseline_pipe-dotnet_rep1` | baseline | `pipe-dotnet.ps1`, rep 1 | completed — 0 / 3 cases connect, every one times out | log, run.json, metrics |
| `hook_pipe-dotnet_rep1` | hook (DLL v1) | `pipe-dotnet.ps1`, rep 1 | completed — 2 / 3; `msbuild-user-only` gets past the wait, then `Access to the path is denied` | log, run.json, metrics, hook logs (back-filled, see Deviations) |
| `hook_pipe-dotnet_rep2`, `_rep3` | hook (DLL v1) | `pipe-dotnet.ps1`, reps 2–3 | completed — 2 / 3 each, same denial | log, run.json, metrics, hook logs |
| `baseline_pipe-win32_rep1` | baseline | `pipe-win32.ps1` | completed — plain name: `WaitNamedPipe=False err=2`, `CreateFile OK`; `LOCAL\`: all OK | log, run.json |
| `hook_pipe-win32_rep1` | hook (DLL v1) | `pipe-win32.ps1` | completed — plain name: `WaitNamedPipe=True` (1 wait rewritten, `local=ok`) | log, run.json, hook logs |
| `baseline_msbuild-m2_rep1` | baseline | `msbuild /m:2`, timeout 150 s | hang — killed at 150 s; 4 `Failed to connect` (timeouts) | log, run.json, commtrace |
| `hook_msbuild-m2_rep1` | hook (DLL v1) | `msbuild /m:2` | completed, fail — no hang (13.7 s), but 10 nodes refused with `Access to the path is denied`, then `FAILED TO CONNECT TO A CHILD NODE` and `MSB6003` (tlog path under `app\`) | log, run.json, commtrace, hook logs |
| `hook2_pipe-dotnet_rep1`–`_rep3` | hook2 (DLL v2) | `pipe-dotnet.ps1`, reps 1–3 | completed — 3 / 3 each | log, run.json, metrics, hook logs |
| `hook2_pipe-win32_rep1` | hook2 | `pipe-win32.ps1` | completed — plain name `WaitNamedPipe=True` | log, run.json, hook logs |
| `hook2_msbuild-m2_rep1` | hook2 | `msbuild /m:2`, rep 1 | completed, pass — 24.7 s, 0 connect failures, `app.exe` prints | log, run.json, commtrace, hook logs |
| `hook2_msbuild-m2_rep2`–`_rep5` | hook2 | `msbuild /m:2`, reps 2–5 | completed, pass each — 23.8 / 26.7 / 20.5 / 15.6 s, 0 connect failures | log, run.json, commtrace, hook logs |
| `baseline_msbuild-m1_rep1`–`_rep3` | baseline | `msbuild /m:1` clean, timed, interleaved with hook2 | completed, pass — 8.45 / 14.84 / 8.14 s | log, run.json |
| `hook2_msbuild-m1_rep1`–`_rep3` | hook2 | same | completed, pass — 10.08 / 7.69 / 8.17 s | log, run.json, hook logs |
| `baseline_measure-start_rep1` | baseline | 20 × `powershell -NoProfile -Command exit` | completed — median 1685 ms | log, run.json |
| `hook2_measure-start_rep1` | hook2 | same | completed — median 1612.5 ms; 21 processes hooked | log, run.json, hook logs |
| `hook2_devenv_rep1`–`_rep3` | hook2 | `devenv.com vscppsample.sln /Build "Debug\|x64"`, one session each | completed, pass each — `2 succeeded, 0 failed`, `app.exe` prints | log, run.json, devenv log, hook logs |
| `host-off_pipe-dotnet_rep1`, `host-off_msbuild-m2_rep1`, `host-hook_pipe-dotnet_rep1`–`_rep3`, `host-hook_pipe-win32_rep1`, `host-hook_msbuild-m2_rep1`–`_rep3` | host-off / host-hook | — | abandoned — driver bug: `cmd` got the script path with escaped quotes and ran nothing (exit 1 in 0 s). Fixed; re-run as the next reps | log, run.json |
| `host-off_pipe-dotnet_rep2` | host-off | `pipe-dotnet.ps1` | completed, pass — 3 / 3 | log, run.json |
| `host-off_msbuild-m2_rep2` | host-off | `msbuild /m:2` | completed, pass — 13.2 s, 0 connect failures | log, run.json, commtrace |
| `host-hook_pipe-dotnet_rep4`–`_rep6` | host-hook | `pipe-dotnet.ps1` | completed, pass — 3 / 3 each; hook logs `inactive (not AppContainer)` | log, run.json, hook logs |
| `host-hook_pipe-win32_rep2` | host-hook | `pipe-win32.ps1` | completed — all six calls OK, as on any host | log, run.json, hook logs |
| `host-hook_msbuild-m2_rep4`–`_rep6` | host-hook | `msbuild /m:2` | completed, pass — 24.2 / 13.0 / 24.7 s, 0 connect failures; every process `inactive` | log, run.json, commtrace, hook logs |
| `hook2_k2fem-clean_rep1` | hook2 | k2fem clean (six projects' `Intermediate\Debug64` and `bin\Debug64\<project>64d.*` deleted), single `devenv.com … /Project "k2fem\k2fem.vfproj"` | completed, pass — `6 succeeded, 0 failed`, 243.5 s; the three C++ projects built in parallel on MSBuild nodes; no `C1902` (step 6.7 not needed) | log (incl. devenv log), run.json, hook logs |
| `hook2_k2fem-nochange_rep1`, `_rep2` | hook2 | no changes | completed, pass — `6 up-to-date`, 72.7 / 76.2 s | log, run.json, hook logs |
| `hook2_k2fem-incremental_rep1` | hook2 | `nasread\Logger.cpp` + `k2fem\sol_101.f90` touched | completed, pass — `2 succeeded, 4 up-to-date`, 72.8 s; only the two files recompiled, `nasread` and `k2fem` relinked | log, run.json, hook logs |
| `hook2_k2fem-incremental_rep2` | hook2 | same, touched again | completed, **fail** — `1 succeeded, 1 failed`: `nasread`'s `link.exe` crashed (`MSB6006`, exit `-1073741819` = `0xC0000005`, faulting module `ntdll.dll`, WER event 17:44:44). `link.exe` didn't load the hook (not a .NET process; absent from the hook logs). `k2fem` itself compiled and linked | log, run.json, hook logs |
| `ext-hook2_k2fem-incremental_rep1`–`_rep5` | extension A: hook2 | k2fem incremental repeated, same touch | completed — 4 / 5 pass; rep3 fails the same way: `nasread`'s `link.exe` `0xC0000005` (faulting module `link.exe` this time, WER 17:50:46) | log, run.json, hook logs |
| `ext-baseline_msbuild-m1-nasread_rep1`–`_rep10` | extension B: no hook (`configs/k2fem-off.json`) | touch `nasread\Logger.cpp`; `MSBuild.exe k2fem.sln /m:1 /t:nasread` (the split build's C++ step) | completed — 10 / 10: `Logger.cpp` recompiled, `nasread` relinked, no error | log, run.json |
| `ext-hook2_msbuild-m1-nasread_rep1`–`_rep10` | extension C: hook2 | same as B, workaround on | completed — 10 / 10, no error; `MSBuild.exe` hooked in every run | log, run.json, hook logs |

## Readings

### pipe-connect pass rate and `msbuild /m:2`, per arm

| arm | pipe-connect pass rate (cases OK / cases run, all runs) | `msbuild /m:2` build outcome (passes / runs) | MSBuild connect failures (sum over runs) | `msbuild /m:2` wall time, s (per run) |
| --- | --- | --- | --- | --- |
| baseline | 0 / 3 | 0 / 1 (hang, killed at 150 s) | 4 (timeouts) | — |
| hook, DLL v1 (diagnosis only) | 6 / 9 (`msbuild-user-only` denied every run) | 0 / 1 (fails in 13.7 s) | 10 (`Access to the path is denied`) | 13.7 |
| hook2, DLL v2 | 9 / 9 | 5 / 5 | 0 | 24.7, 23.8, 26.7, 20.5, 15.6 (median 23.8) |
| host-off | 3 / 3 | 1 / 1 | 0 | 13.2 |
| host-hook | 9 / 9 | 3 / 3 | 0 | 24.2, 13.0, 24.7 |

Host wall times swing 13–25 s with and without the hook, so the sandbox `/m:2` times (16–27 s) can't be compared against the host from these few runs.

### devenv and k2fem, hook2

| workload | build outcome (passes / runs) | devenv time to build start, s (per run) | build wall time, s (per run) | split build, no hook (analysis, 1 run), s |
| --- | --- | --- | --- | --- |
| `vs-cpp-sln`, `devenv.com /Build` | 3 / 3 | 72.6, 54.7, 55.3 | 91.0, 73.0, 74.6 | — (hangs; analysis: build start at 68 s) |
| k2fem clean | 1 / 1 | ~57 (log line) | 243.5 | 251 |
| k2fem no changes | 2 / 2 | ~55 | 72.7, 76.2 | 78 |
| k2fem one `.cpp` + one `.f90` touched | 1 / 2 | ~55 | 72.8 (pass), 73.7 (fail) | 81 |
| extension A: k2fem incremental again | 4 / 5 | — | 80.2, 69.5, 72.6 (fail), 68.9, 68.1 | — |

- k2fem builds with the single `devenv.com … /Project "k2fem\k2fem.vfproj"` command: the three C++ projects run in parallel on MSBuild nodes (clean: `NanoCompat`, `SolverPipeWin`, `nasread` started within 0.5 s of each other). No `C1902`, so the `_CL_=/Z7` fallback (Procedure step 6.7) wasn't needed. Times match the split build within a few seconds; devenv's ~55 s startup dominates every incremental build.
- The incremental failures: `nasread`'s incremental `link.exe` crashes with `0xC0000005`, 2 of 7 devenv incremental builds (rep2 here, rep3 of extension A). `link.exe` is native and never loads the hook (absent from every hook log).

### `nasread` relink crash, by setting (extensions)

| setting | hook | `link.exe` runs under | `link.exe` crashes / runs |
| --- | --- | --- | --- |
| k2fem incremental, `devenv.com` (approved runs + extension A) | on | out-of-process MSBuild node | 2 / 7 |
| extension C: `MSBuild.exe /m:1 /t:nasread` | on (MSBuild hooked) | the main MSBuild process | 0 / 10 |
| extension B: `MSBuild.exe /m:1 /t:nasread` | off | the main MSBuild process | 0 / 10 |

The hook itself being loaded doesn't produce the crash (C: 0 / 10). It shows only on the path the hook opens — devenv building C++ on an out-of-process node — at 2 / 7, which against 0 / 20 is suggestive, not conclusive (one-sided Fisher exact test vs. C, p ≈ 0.15). Cause not found. Unverified candidate: devenv's in-IDE C++ build path, e.g. `link` using the PDB server, which is broken in the sandbox (analysis, PDB server; out of scope).

### Hook activity, hook2 (summed over a workload's runs)

| workload (runs) | processes that loaded and hooked, by exe (count) | rewritten waits that reached the pipe via `LOCAL\` | DACLs patched |
| --- | --- | --- | --- |
| `pipe-dotnet` (3) | powershell 3 | 9 | 9 |
| `msbuild /m:2` (5) | MSBuild 10, powershell 5, VCTIP 5 | 5 | 10 |
| devenv `vs-cpp-sln` (3) | devenv 3, MSBuild 3, ServiceHub controller 6, VcxprojReader 2, VCTIP 3, BackgroundDownload 3 | 8 | 6 |
| k2fem clean (1) | devenv 1, MSBuild 3, ServiceHub controller 2, VCTIP 2, BackgroundDownload 1 | 6 | 6 |

- Every process ran 64-bit (101 starts, all `bits=64`): `MSBuild.exe` is `Bin\amd64`, devenv 2022 is x64. The x86 DLL loaded only in a host smoke test (32-bit PowerShell, `inactive`); it's untested in a sandbox.
- PowerShell itself creates a pipe with an explicit DACL at startup (`\\.\pipe\PSHost.<…>.powershell`, its debugger-attach pipe), so v2 patches one DACL per PowerShell process — same container only.
- No ServiceHub *host* process appears in any hook log. Hosts on disk: `ServiceHub.Host.CLR.*` (.NET Framework, would be covered), `ServiceHub.Host.CoreCLR` and `ServiceHub.Host.Extensibility` (.NET 6, `runtimeconfig.json` — not covered), `ServiceHub.Host.Node.x86` (Node.js). devenv's startup (55–73 s) is not shortened by the hook.

### Overhead, hook2 vs baseline

| quantity | baseline | hook2 | hook2 − baseline |
| --- | --- | --- | --- |
| managed start overhead: `powershell -NoProfile -Command exit`, median of 20, ms | 1685 (range 1534–2336) | 1612.5 (range 1513–2431) | −72.5 ms |
| build time overhead: clean `msbuild /m:1` of `vs-cpp-sln`, median of 3, s | 8.45 (8.14, 8.45, 14.84) | 8.17 (7.69, 8.17, 10.08) | −3.3 % |

Both differences are well inside the run-to-run spread: no measurable overhead, at a resolution of roughly ±150 ms per start and ±20 % per build.

### Side effects seen

- Event log: the CLR writes `.NET Runtime` event 1022 to the Application log for every profiled process — "The profiler was loaded successfully. Profiler CLSID: '{2D2CAFA2-…}'". 109 such events from these runs; anything that collects Application logs (SIEM) sees them.
- Defender: no detection, block or quarantine; no Defender event names `pipefix` or `sbx`. 17 cloud-protection lookups (event 2010) happened during the runs, not attributable. The company EDR's console wasn't checked — not visible from this machine.
- devenv crashes in `KERNELBASE.dll` (`0xC0000005`, offset `0x9bc33`) are in the log at 15:35 and 15:58 — before the DLL was first built (~17:00); WER reported one of them again at 17:42. Pre-existing, not caused by the hook.
- The .NET connect loop spins while a node's pipe doesn't exist yet: v1 logged 4711 not-found waits in one `msbuild /m:2`. Same loop as on the host; the hook adds one extra `WaitNamedPipe` call per spin.

## Deviations from the approved design

- Hook log location: in an AppContainer `GetTempPath` returns the container's `…\AppData\Local\Packages\sandbox.{GUID}\AC\Temp` (new per session), not the session's `%TEMP%`. The DLL is unchanged; the driver collects `sbx-pipefix\*.log` from every `Packages\*\AC\Temp` under the sandbox profile. `hook_pipe-dotnet_rep1`'s logs were copied in by hand after the run and its metrics and ledger row recomputed.
- Diagnose-and-fix round 1 (allowed by the Procedure): DLL v1 fixed the wait but not MSBuild. MSBuild creates its node pipes with a DACL granting only the user's SID; an AppContainer client's access check also needs its container SID, so every node connect was denied (`hook_msbuild-m2_rep1`, and the `msbuild-user-only` probe case). DLL v2 (commit `ca1290f`) also hooks `kernelbase!CreateNamedPipeW`: in an AppContainer, a pipe created with an explicit DACL gets a read/write allow entry for the creating process's own container SID. Spec updated in the same commit. v2 also logs only every 1000th not-found fallback (v1 logged 4711 lines in one build). Arm `hook2` = the hook arm with DLL v2; all hook-arm criteria are read from `hook2` runs. `hook` (v1) runs are kept as the diagnosis trail. v1 DLLs: `sbx-install-v1\pipefix\`.
- Sandbox configs also mount `poc/pipe-hook` read-only, so the session can run the run scripts. Not listed under Held fixed; no effect on pipes.
- Driver bug: the first nine host-arm runs passed the script path to `cmd` with escaped quotes and ran nothing; abandoned and re-run as the next reps (see Runs).
- Hook-arm DLL, final: v2 = commit `ca1290f`; packaged sbx = this branch at commit `ab41e59` plus that DLL (`tools/package.py` unchanged since).
- Extensions A–C (after the approved runs were complete; labelled `ext-` in run dirs): added to locate the `link.exe` crash. They don't change the answer, which is read from the approved runs only.
- Run helpers (`poc/pipe-hook/`, gitignored): `drive.py` (the Procedure's driver), `configs/`, `scripts/` (thin wrappers around the analysis' probes; `msbuild-m2.cmd` and `devenv.cmd` add `START` / `END` timestamps, `msbuild-m2.cmd` also runs `app.exe`).

## Answer

Criteria (`experiment.md`, What counts as an answer), against the approved runs, hook arm = hook2:

| criterion | needed | measured | met |
| --- | --- | --- | --- |
| Moot: a baseline re-run passes | — | pipe 0 / 3, `/m:2` hangs | no — not moot |
| pipe-connect pass rate | 9 / 9 | 9 / 9 | yes |
| `msbuild /m:2` | 5 / 5, 0 connect failures | 5 / 5, 0 | yes |
| devenv `vs-cpp-sln` | 3 / 3 | 3 / 3 | yes |
| k2fem | 5 / 5, incremental recompiles only touched files | 4 / 5 — incremental rep2: `nasread` `link.exe` access violation | **no** |
| hook activity | hooked + rewrites in `MSBuild.exe` every run, `devenv.exe` in devenv runs | yes, every run | yes |
| host-hook vs host-off | same outcomes, every process `inactive` | same; all `inactive` | yes |
| managed start overhead | ≤ 100 ms | −72.5 ms (spread ±~150 ms) | yes |
| build time overhead | ≤ 10 % | −3.3 % (spread ±~20 %) | yes |
| stop rule (EDR block) | — | not fired (Defender silent; company EDR unknown) | — |

Answer: **Partial**, by the committed rule — the pipe and `msbuild /m:2` conditions hold, and one k2fem run failed for a cause other than the pipe connect (`link.exe` `0xC0000005`; the node connected, hook log `local=ok`).

In substance more than "MSBuild only": with the hook (after one diagnose-and-fix round),
- `msbuild /m:2` works in a sandbox: 5 / 5 runs, 0 connect failures (baseline hangs);
- `devenv.com` builds a C++ solution in a sandbox: 3 / 3 (baseline hangs);
- k2fem builds with the single `devenv.com` command, clean and no-change, at split-build speed (243.5 s vs 251 s clean; 72.7–76.2 s vs 78 s no-change);
- but devenv's incremental C++ link of `nasread` crashed in 2 of 7 builds (approved + extension A), versus 0 of 20 single-node relinks with or without the hook (extensions B, C). Cause unknown; the hook isn't loaded in `link.exe`.

Two gaps, not one: v1 (the wait fix alone) left MSBuild refused with `Access to the path is denied`. MSBuild's node pipes grant only the user, and an AppContainer client also needs its container SID. v2 grants the creating process's own container SID — the fix needs both hooks.

What it changes:
- Option E (analysis) is feasible: registry-free CLR profiler loading works inside MXC AppContainers, and two small kernelbase hooks make .NET Framework pipe IPC work there. No measurable overhead.
- Not ready to enable for anyone: the incremental-link crash needs a cause (next step: repeat devenv incremental builds of `vs-cpp-sln`, and of k2fem with `nasread`'s link run outside the node, to separate devenv, node and PDB-server effects); IT has to clear the COR_PROFILER technique; the x86 DLL is untested in a sandbox.
- No user docs until then (Procedure step 1). The switch stays experimental and off by default.

Risks (from `experiment.md`):
- Detection: loading a DLL through `COR_PROFILER` is MITRE ATT&CK [T1574.012](https://attack.mitre.org/techniques/T1574/012). Here the CLR also logs event 1022 naming the profiler CLSID for every process. Defender didn't react on this machine; the company EDR is unknown. Clear with IT before anyone else uses it.
- One profiler per process: the switch conflicts with coverage tools, profilers and some debuggers in the sandbox (sbx refuses `COR_*` variables in the config while the workaround is on).
- Maintenance: native hooking code, now two hooks (wait + pipe DACL), two bitnesses, Detours. Kept behind the switch so it can be dropped once Microsoft fixes `WaitNamedPipe` in process containers.
- Isolation: the DACL hook widens access only to the creating process's own container — other sandboxes and the host gain nothing. It applies to every pipe a hooked process creates with an explicit DACL (e.g. PowerShell's `PSHost` pipe), not just MSBuild's.

## Follow-up: `link.exe` crash (after the write-up; doesn't change the Answer)

Run dirs `diag-*` and `fix-hook3_*` in the run root; helper scripts and test programs in `poc/pipe-hook/diag/`.

Cause, found: `link`'s restart for a full link + `VS_UNICODE_OUTPUT` + MXC's strict handle checking. The hook didn't cause it; it only made Visual Studio C++ builds reach `link` in a sandbox at all.

### What triggers it

All runs: `nasread\Logger.cpp` touched, `nasread` built alone, k2fem sandbox.

| setting | hook | `VS_UNICODE_OUTPUT` given to tools | `link.exe` crashes / runs |
| --- | --- | --- | --- |
| MSBuild, forced out-of-process node (`MSBUILDNOINPROCNODE=1`) | on | no | 0 / 21 |
| same | on | yes (`VCTOOLTASK_USE_UNICODE_OUTPUT=true`) | 7 / 20 — exactly every third run |
| same, on the host | — | yes | 0 / 9 |
| MSBuild `/m:1` | on | yes | 3 / 9 |
| MSBuild `/m:1` | off | yes | 3 / 9 (+ 2 of reps 10–16) |
| MSBuild `/m:1`, `/p:TrackFileAccess=false` (no `Tracker.exe`, no FileTracker) | off | yes | 2 / 6 |
| MSBuild `/m:1` (extensions B, C) | off / on | no | 0 / 20 |

- `VS_UNICODE_OUTPUT` is what devenv adds: MSBuild's C++ tasks (`TrackedVCToolTask.BeginUnicodeOutput`, decompiled) create an inheritable anonymous pipe and pass its write handle to `cl` / `link` in `VS_UNICODE_OUTPUT` whenever `BuildingInIde` (= devenv's global `BuildingInsideVisualStudio`) or `VCTOOLTASK_USE_UNICODE_OUTPUT=true`. Command-line MSBuild doesn't — which is why only the devenv path crashed.
- The crashing run is always the incremental link that falls back to a full link: `link` restarts itself (a second `link.exe`, same command line) and the **restarted child** faults (WER's faulting pid = the child). On the host the same restart happens and succeeds.

### Why it crashes

- Stack of the restarted child at the fault (`diag/catch_link_crash.py`: attaches with the Win32 debug API, walks with `dbghelp`, Microsoft public symbols): `LinkExceptionFilter → PrintLogo → OutputInit → ucrtbase!_open_osfhandle → KernelBase!GetFileType → KiRaiseUserExceptionDispatcher → … → LinkExceptionFilter`, 33+ times, until the stack is gone. The faults seen before (`GetFileType+0x72` — a `call`, `ntdll!__chkstk` — a stack probe, assorted `ucrtbase` / `link.exe` offsets) are all stack exhaustion.
- `GetFileType` raises only because the container enforces strict handle checking (`diag/hop/strict.c`): sandbox `RaiseExceptionOnInvalidHandleReference=1`, permanently enabled, `GetFileType(bogus)` → exception `0xC0000008`; host: policy off, `GetFileType(bogus)` → returns 0, error 6. Set by MXC, not by sbx or the hook. The `0xC0000008` crashes of `git.exe` / `devenv.exe` earlier in the event log fit the same mitigation (inferred).
- So the child's `VS_UNICODE_OUTPUT` handle is invalid. Handle inheritance itself works in the sandbox (`diag/hop/hop.c`: an inheritable pipe handle named in `VS_UNICODE_OUTPUT` stays usable through three process generations, host and sandbox), and `link` restarts with `bInheritHandles=TRUE` (disassembly of its `CreateProcessW` call). Likely the parent closes its output handle before restarting — inferred, not verified. On the host the invalid handle is harmless (`GetFileType` returns an error, `link` falls back); in the container it's fatal.
- Not the cause: FileTracker. VS 2022 tools here get FileTracker 18.0 injected from `C:\Program Files (x86)\MSBuild\15.0\FileTracker` (installed with VS 2026 Build Tools on 2026-12-01) on every path, crashing or not; turning tracking off doesn't stop the crash.

### Fix

DLL v3 (commit `db61412`, spec updated in the same commit): the hook also patches `kernelbase!CreateProcessW` and, in an AppContainer, removes `VS_UNICODE_OUTPUT` from the child's environment (given Unicode block, or the process's own when none is given). `cl` / `link` then write to stdout, which MSBuild's tool task captures anyway — the command-line path. Unit-tested filter: `tests/pipefix/env_block_test.cpp`, 10 / 10, run by `tools/build_pipefix.py`.

| check, DLL v3 | before (v2) | after (v3) |
| --- | --- | --- |
| MSBuild `/m:1`, `VS_UNICODE_OUTPUT` on, 9 runs (3 restart cycles) | 3 / 9 crash | 0 / 9; the four restarts (2 `link.exe` each) all link; the 39 `LNK4099` warnings still reach the log |
| `devenv.com` k2fem incremental, 6 runs | 2 / 7 crash (approved runs + extension A) | 6 / 6 pass, `2 succeeded, 0 failed`; restarts in runs 2, 4, 6; 66–70 s per build |
| `pipe-dotnet.ps1` / `msbuild /m:2` / devenv `vs-cpp-sln` (regression, 1 run each) | pass | pass, pass (0 connect failures), pass |

- Cost: in devenv, `cl` / `link` messages arrive through stdout in the console code page instead of UTF-16, so non-ASCII text in diagnostics may be mangled (not tested). Only in sandboxes with the workaround on.
- Limit: only children of hooked (.NET Framework) processes lose the variable. In VS 2022 only MSBuild's C++ tasks set it, so that covers devenv builds; a native tool that sets it itself isn't covered.
- Installed for these runs by copying the v3 DLLs into `sbx-install\pipefix\` (v2 DLLs kept in `sbx-install-v2-pipefix\`); the rest of the install is unchanged.

## Follow-up: k2fem.sln (after the write-up; doesn't change the Answer)

Whole solution, `devenv.com k2fem.sln /Build "Debug|x64"` (or `/Rebuild`), in a sandbox with the k2fem config; driver script `poc/pipe-hook/scripts/k2fem-sln.cmd`. Run dirs `split_k2fem-sln*`, `all*_k2fem-sln*`, `z7t_*`, `final_*`, host references `host_k2fem-sln_rep*`. Boost (`BOOST_PATH`, installed by the user mid-run) mounted read-only. 14 projects aren't in the `Debug|x64` solution configuration and are always skipped.

### Issues found

| issue | symptom | on the host too? | resolution |
| --- | --- | --- | --- |
| Boost not installed | 7 test projects: `C1083` on `boost/test/*.hpp`, `boost/filesystem.hpp` | yes | machine prerequisite — user installed Boost 1.71; sbx config mounts it read-only |
| `compsec` link conflict | `LNK2005 frexp already defined in libmmt.lib`, `LNK1169` | yes, identical | project / toolchain issue (Intel `libmmt` vs UCRT); not touched — repo files are out of bounds |
| Intel compiler PDB unreachable | `k2fem2D` (`icl`, 93 files): 91 × `error code 23 … opening pdb`, each after a timeout; build still "succeeds" | no (0) | workaround `intel-z7`, environment part |
| Intel C++ recompiles everything on every build | no-change build of `k2fem2D` recompiles 91 files: the ICL task tracks `vc143.pdb` as an output, which the sandbox never writes | no | workaround `intel-z7`, MSBuild part (`ForceImportAfterCppTargets`) |
| ServiceHub can't find its controller | client polls `Directory.GetFiles(@"\\.\pipe\", name)`; container pipes are listed as `Sessions\1\AppContainerNamedObjects\<SID>\name`; controller exits idle after 15 s; `ControllerConnectionTimeoutException` in 24 / 24 sandboxed devenv sessions checked; slow, variable start; devenv crash `0xC0000008` in 2 of 4 runs | no | workaround `find-named-pipe` |
| `VSCommon` registry closed to containers | `ConnectedUserPackage` and the identity service: `SecurityException` on `HKCU\Software\Microsoft\VSCommon` | no | workaround `vs-common-registry` |

- The `0xC0000008` devenv crashes: when a package fails to load, `CVsPackageInfo::AfterFailedLoad` writes a message through `VSWriteConsoleW` → `WriteFile` on an invalid handle; the container's strict handle checking raises (as in the `link.exe` crash). Stack caught with `diag/catch_exception.py` (generalised `catch_link_crash.py`). Usually handled, sometimes fatal. Not fixed at the source — the workarounds remove the package failures that trigger it.
- A placeholder `vc143.pdb` (empty file) stops the recompiles but breaks the next host compile (`error #31000: corrupt PDB file`) — rejected; the MSBuild part of `intel-z7` asks for `/Z7` instead, so no compiler PDB is tracked.

### Readings

| check | before | after |
| --- | --- | --- |
| `k2fem2D` rebuild, MSBuild `/m:1` | 91 × error 23, 5.6 min | 0, 2.2 min |
| `k2fem2D` no-change build after a sandbox rebuild | 91 files recompiled, 2.3 min | 0 files, 2.4 s |
| devenv start → "Build started" (s, per run) | 47, 275, 69, 50, 54, 69 (`split_k2fem-sln_rep1–5`, `shtrace`) | 29–57, median 36 (10 runs after `find-named-pipe`); host 9.5–10 |
| ServiceHub controller connect | fails, 24 / 24 sessions | connects; hook log `find #n <controller pipe> in container` |
| packages failing to load (activity log) | Global Hub Client, ConnectedUser | none |
| devenv `0xC0000008`, caught by the debugger | fatal in 2 / 4 runs (Boost runs, two workarounds) | 0 in 7 runs (all five workarounds) |

Final runs, all five workarounds, installed package (`final_*`):

| run | result | total time (s) | files compiled | error 23 |
| --- | --- | --- | --- | --- |
| `/Rebuild` | 31 succeeded, 1 failed (`compsec`) | 387 | 617 | 0 |
| no-change build 1 | 2 succeeded, 1 failed, 29 up-to-date | 50 | 17 (`compositeSection-fortran`, once after the rebuild) | 0 |
| no-change build 2 | 1 succeeded, 1 failed, 30 up-to-date | 43 | 0 | 0 |

### Left as is

- devenv still hands `k2fem2D` to MSBuild on every no-change build; MSBuild compiles nothing (~1 s). Setting the debug format at evaluation time too didn't change devenv's decision.
- `ConnectedUserManager` still logs `UnauthorizedAccessException` from `CreateSubKey` on `VSCommon` (`GetIdeUserContextAsync`) — caught by VS; a create can't be answered "not found". Account features are off in the sandbox.
- `icl` projects built alternately on host and in a sandbox recompile once per switch (`/ZI` vs `/Z7` in the command line).
- The invalid console handle in devenv stays: any other package that fails to load in a sandbox can crash devenv the same way.
- `compositeSection-fortran` recompiled once after a `/Rebuild` in which `compsec` failed, then settled; not investigated.
