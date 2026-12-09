# Pipe hook — Experiment

Status: approved
Last updated: 2026-12-09

Background: [analysis.md](../analysis.md) — Named pipes, devenv.com, k2fem, Option E.

Terms:
- Pipe hook — a native DLL that intercepts `WaitNamedPipeW` / `WaitNamedPipeA` in `kernelbase.dll` and retries a plain `\\.\pipe\<name>` as `\\.\pipe\LOCAL\<name>`.
- CLR profiler — a native COM DLL the .NET Framework runtime (CLR) loads into every managed process at startup when `COR_ENABLE_PROFILING=1`, `COR_PROFILER=<CLSID>` and `COR_PROFILER_PATH_32` / `_64=<dll>` are set. Registry-free since .NET Framework 4 ([Registry-Free Profiler Startup and Attach](https://learn.microsoft.com/en-us/previous-versions/dotnet/netframework-4.0/ee471451(v=vs.100))). Here it does nothing but install the pipe hook.
- Workaround switch — a new, off-by-default sbx config entry that makes sbx set those variables in a session, pointing at the DLL in sbx's install folder.
- Hang — a build that hasn't exited when its timeout hits; the driver then ends the session with `sbx stop`.

## Question

With the pipe hook loaded as a CLR profiler through the workaround switch, do .NET Framework named-pipe connects succeed in an sbx sandbox — so that `msbuild /m:2` and `devenv.com` build `poc/vs-cpp-sln`, and `devenv.com` alone builds `k2fem\k2fem.vfproj` clean and incrementally — with no change to pipe behaviour on the host, and at most 100 ms extra start time per managed process?

## Metrics

### pipe-connect pass rate
- Answers: does a .NET Framework `Connect` reach a pipe in the sandbox at all. Leaves open whether MSBuild's handshake succeeds.
- Quantity: cases printing `PIPE <case> OK` / cases run (3 cases per run: `default`, `msbuild-user-only`, `user+allapppackages`).
- Aggregation: summed over all runs of an arm.
- Read from: `probes/pipe-dotnet.ps1` output, `out.log` of the run.
- Provenance: new; the probe is from the analysis.

### hook activity
- Answers: whether the hook, not something else, made the difference — which processes loaded the DLL, at which bitness, whether it hooked, how many waits it rewrote.
- Quantity: per process: exe path, pointer size, AppContainer yes/no, hook installed yes/no; per process counters: waits rewritten, rewritten waits that succeeded, fallbacks to the original name.
- Aggregation: list per run; totals per exe name.
- Read from: the DLL's log, one file per process, `%TEMP%\sbx-pipefix\<pid>.log`, written only when `SBX_PIPEFIX_LOG=1`; copied from the sandbox profile into the run dir.
- Provenance: new.

### build outcome
- Answers: does the build finish and produce working output.
- Quantity: `pass` / `fail <reason>` / `hang`. Pass for `vs-cpp-sln`: exit 0, `x64\Debug\app.exe` built in this run and prints its output. Pass for k2fem: exit 0, devenv summary with `0 failed`, `bin\Debug64\k2fem64d.exe` newer than the run's start (or, for no-change runs, `up-to-date` for all six projects).
- Aggregation: count of passes / runs per arm and workload.
- Read from: `run.json` (exit, hang) and `out.log`.
- Provenance: new; same pass condition the analysis used.

### MSBuild connect failures
- Answers: did any MSBuild node handshake time out on the pipe, even in a build that eventually passed.
- Quantity: count of lines containing `Failed to connect to pipe` in `MSBuild_CommTrace_PID_*.txt`.
- Aggregation: sum per run.
- Read from: `commtrace\` (`MSBUILDDEBUGCOMM=1`, `MSBUILDDEBUGPATH`), copied into the run dir.
- Provenance: reused from the analysis (Named pipes).

### k2fem build wall time
- Answers: what the single-command build costs against the split build. A reading, not a pass criterion.
- Quantity: seconds from the build command's start to its `RESULT` line, one session per build, session start excluded.
- Aggregation: per run; median where there are 2.
- Read from: timestamped `START` / `RESULT` lines in `out.log`.
- Provenance: reused from the analysis (k2fem): clean 251 s, no changes 78 s, one `.cpp` + one `.f90` touched 81 s — split build, not re-run.

### devenv time to build start
- Answers: whether the hook also shortens devenv's ~55 s startup (inferred in the analysis to be ServiceHub pipe timeouts). A reading.
- Quantity: seconds from `devenv.com` start to its first `Build started` line.
- Aggregation: median per arm and workload.
- Read from: driver's per-line timestamps in `out.log`.
- Provenance: new; analysis has 68 s for `vs-cpp-sln` (baseline, reused).

### managed start overhead
- Answers: the per-process cost of loading the profiler and installing the hook.
- Quantity: wall time of `powershell -NoProfile -Command exit`, in ms.
- Aggregation: median of 20 runs, hook minus baseline.
- Read from: `measure-start.ps1` output (`Stopwatch` around each `Start-Process -Wait`).
- Provenance: new.

### build time overhead
- Answers: the hook's cost on a build that already works without it.
- Quantity: wall time of a clean `msbuild vscppsample.sln /m:1`, s.
- Aggregation: median of 3, hook / baseline − 1, %.
- Read from: timestamped `START` / `RESULT` lines.
- Provenance: new.

## Arms

| arm | what differs from baseline |
| --- | --- |
| baseline | — sandbox, prototype sbx, workaround switch off |
| hook | workaround switch on: sbx sets the four `COR_*` variables; DLL loaded from sbx's install folder |
| host-off | no sandbox; host shell, no `COR_*` variables |
| host-hook | no sandbox; host shell with the four `COR_*` variables set by hand to the same DLLs |

Runs per arm (timeouts in brackets):

| workload | baseline runs | hook runs | host-off runs | host-hook runs |
| --- | --- | --- | --- | --- |
| `pipe-dotnet.ps1` [60 s] | 1 | 3 | 1 | 3 |
| `pipe-win32.ps1` [60 s] | 1 | 1 | — | 1 |
| `msbuild-nodes.cmd`, `/m:2` [150 s baseline, 300 s otherwise] | 1 | 5 | 1 | 3 |
| `devenv.cmd`, `vs-cpp-sln` [420 s] | reused: hangs, 4 runs | 3 | — | — |
| `msbuild /m:1` clean, timed [180 s] | 3 | 3 | — | — |
| `measure-start.ps1`, 20 starts [300 s] | 1 | 1 | — | — |
| k2fem clean [900 s] | reused: split build | 1 | — | — |
| k2fem no changes [420 s] | reused: split build | 2 | — | — |
| k2fem one `.cpp` + one `.f90` touched [420 s] | reused: split build | 2 | — | — |

- Why these counts: a hang is binary and was 100 % reproducible in the analysis, so one baseline run per workload confirms the bug still exists today. Hook runs repeat 3–5× where cheap, to catch a flaky handshake (MSBuild retries nodes, so an intermittent pass would hide a 30 s stall — see MSBuild connect failures). k2fem clean costs ~5 min, so once.

## Held fixed

- Machine and OS: this VM, Windows 11 build 26300.
- Toolchain: VS 2022 Community 17.1, MSVC 14.31, Intel Fortran Classic 2021.6 (`ifort`). MSBuild as `vcvars64.bat` puts it on `PATH` — the run records which `MSBuild.exe` (`where msbuild`) and its bitness from hook activity.
- sbx: one prototype build of this branch, installed to the run root's `sbx-install\`, data folder `SBX_DATA=%LOCALAPPDATA%\sbx-ph` (short: profiles nest under it). Baseline and hook arms differ only in the switch. The user's installed sbx (`C:\tools\sbx`) and data folder stay untouched.
- Sandbox configs, in `poc/pipe-hook/configs/` (gitignored), passed with `--config`:
  - `vs-cpp-sln-{off,on}.json` — `poc/vs-cpp-sln/.sandbox/config.json` (rw project, ro VS instance folder, cmd, network none, `CL=/MP`, `_CL_=/Z7`) + `SBX_PIPEFIX_LOG=1` + switch off / on.
  - `k2fem-on.json` — `poc/k2fem/config.json` (no `CL` / `_CL_`, `__INTEL_POST_FFLAGS=/Z7`) + `SBX_PIPEFIX_LOG=1` + switch on.
- Each devenv build in its own fresh session, as in the analysis (devenv cold-starts per session).
- k2fem build command: `devenv.com k2fem.sln /Build "Debug|x64" /Project "k2fem\k2fem.vfproj" /Out "%TEMP%\devenv-k2fem-<tag>.log"` (`poc/k2fem/devenv-k2fem.cmd`). No MSBuild step.
- k2fem clean: delete `{nasread,SolverPipeWin,NanoCompat,k2fem,freeload,k2femmkl}\Intermediate\Debug64` and those projects' `bin\Debug64\<project>64d.*` (all gitignored). Incremental: touch `nasread\Logger.cpp` and `k2fem\sol_101.f90` (timestamps only). No tracked file in the k2fem repo changes; `git status` checked before and after.
- Host arms: same probes, from a plain host `cmd` with the same `vcvars64.bat`.

## Procedure

Time box: 4 h for steps 1–4 (build the prototype). If the hook arm fails at step 6, at most 2 diagnose-and-fix rounds (e.g. profiler not loaded, wrong bitness), each recorded as a deviation; then stop and write up.

Stop rule: if Defender or the company EDR blocks, quarantines or alerts on the DLL, stop, record what happened, and don't work around it — no renaming, re-signing or other evasion.

1. Spec the workaround switch in `specs/spec.md` (Configuration), marked experimental, before code:
   - Config: `"workarounds": ["wait-named-pipe"]`. Default: empty. An unknown name → one-line warning, ignored.
   - When on, sbx sets in the session: `COR_ENABLE_PROFILING=1`, `COR_PROFILER=<the DLL's CLSID>`, `COR_PROFILER_PATH_64=<install>\pipefix\x64\sbx-pipefix.dll`, `COR_PROFILER_PATH_32=<install>\pipefix\x86\sbx-pipefix.dll`.
   - Refuse to start when the switch is on and the config's `environment` sets any `COR_ENABLE_PROFILING` / `COR_PROFILER*` — only one profiler per process.
   - Off: no `COR_*` variables set by sbx.
   - User docs (`README.md`, `docs/`) untouched; no `/docs-update` until this experiment answers yes.
2. Write failing tests first (`tests/`), then implement: config parsing of `workarounds`; `EnvironmentBuilder` sets the four variables only when on, paths from `InstallLayout`; the conflict refusal. Commit each.
3. Pipe hook DLL, `src/pipefix/` (C++):
   - Hook library: Microsoft Detours (MIT, [github.com/microsoft/Detours](https://github.com/microsoft/Detours)) — permissive, Microsoft-maintained, x86 / x64 / ARM64 (MinHook, BSD-2, is x86 / x64 only). Fetched at a pinned commit by the build script into `artifacts/` (gitignored), never committed.
   - COM: `DllGetClassObject` → class factory → object implementing `ICorProfilerCallback3` (all methods `S_OK`; `corprof.h` from the .NET Framework SDK if installed, else hand-declared). `Initialize`: event mask `COR_PRF_MONITOR_NONE`, install the hook, pin the module (`GetModuleHandleEx` with `GET_MODULE_HANDLE_EX_FLAG_PIN` — the CLR may unload it), return `S_OK`.
   - Install the hook only when the process token is an AppContainer (`TokenIsAppContainer`); otherwise log `inactive` and do nothing.
   - Hook one function, `kernelbase!WaitNamedPipeW` (Detours `DetourAttach` in one transaction; original reached through the trampoline pointer). It covers every caller: `kernel32!WaitNamedPipeW` is a one-instruction `jmp` through kernel32's import of `api-ms-win-core-namedpipe-l1-1-0!WaitNamedPipeW`, and `kernel32!WaitNamedPipeA` converts the name and calls through the same import (`dumpbin /exports` and `/disasm` of this machine's kernel32; kernelbase exports only the W form).
   - Hooked `WaitNamedPipeW(name, t)`: name starts with `\\.\pipe\` (case ignored) and the rest doesn't start with `LOCAL\` → call the original with `\\.\pipe\LOCAL\<rest>`; if that fails with `ERROR_FILE_NOT_FOUND`, call the original with `name`. Anything else → original unchanged.
   - Link Detours statically (`detours.lib`) and the CRT statically (`/MT`): one self-contained DLL per bitness. Detours' injection helpers (`withdll`, `DetourCreateProcessWithDllEx`) aren't used — the CLR does the loading. Ship Detours' MIT notice next to the DLLs.
   - Log (hook activity) only with `SBX_PIPEFIX_LOG=1`.
   - Build script `tools/build_pipefix.py`: Detours `nmake` + `cl` / `link` for x64 and x86 via `vcvars64.bat` / `vcvars32.bat` → `artifacts/pipefix/{x64,x86}/sbx-pipefix.dll`. `tools/package.py` copies them to `pipefix\` in the zip. Commit.
4. Package (`tools/package.py`), extract to `<run root>\sbx-install\`, `set SBX_DATA=%LOCALAPPDATA%\sbx-ph`, `sbx install`.
5. Driver `poc/pipe-hook/drive.py <run-name> --project <dir> --config <file> --timeout <s> --script <file>` (python): sets `SBX_DATA`; pipes the script's lines plus `exit 0` into `<install>\sbx.exe start <dir> --config <file>`; writes every output line with a host timestamp to `<run dir>\out.log`; on timeout runs `sbx stop` and records `hang`; writes `run.json` (arm, workload, exit, wall s, hang); copies `%TEMP%\sbx-pipefix\*.log` and `commtrace\` out of the sandbox (profile path from `sbx status`) and clears them. Host arms: same driver, `--host` runs the script with `cmd /c` instead (host-hook adds the four `COR_*` variables and `SBX_PIPEFIX_LOG=1` to its environment).
6. Runs, in this order (each line = the Arms table's counts):
   1. baseline, then hook: `powershell -ExecutionPolicy Bypass -File probes\pipe-dotnet.ps1`, `probes\pipe-win32.ps1`.
   2. baseline, then hook: `probes\msbuild-nodes.cmd`.
   3. baseline and hook interleaved: `msbuild vscppsample.sln /m:1` clean (outputs deleted first), timed; `measure-start.ps1`.
   4. hook: `probes\devenv.cmd ph-<i>`.
   5. host-off, then host-hook: `pipe-dotnet.ps1`, `pipe-win32.ps1` (host-hook only), `msbuild-nodes.cmd`.
   6. k2fem hook, from `C:\Users\michael\code\k2fem`: clean; no changes ×2; touch the two files, build; repeat touch + build.
   7. If and only if a k2fem hook build fails with `C1902` (PDB server, out of scope): add `_CL_=/Z7` to `k2fem-on.json` and redo step 6 once; record it as a deviation.
7. Readings, no criterion: `dir /s /b "C:\Program Files\Microsoft Visual Studio\2022\Community\Common7\ServiceHub\Hosts\*.exe"` — which ServiceHub hosts are .NET Framework (covered) vs .NET (`CORECLR_*`, not covered); whether `.NET Runtime` entries in the Application event log appear per profiled process during the runs; any Defender / EDR notification.

## Artifacts

- Run root: `C:\Users\michael\code\experiments_output\experiment-pipe-hook\`
- Run dir naming: `<arm>_<workload>_rep<i>`, e.g. `hook_msbuild-m2_rep3`, `hook_k2fem-incremental_rep2`, `host-hook_pipe-dotnet_rep1`.
- Heavy artifacts: prototype sbx install (~150 MB, once, `sbx-install\`); Detours build tree (~50 MB, once, `artifacts/`); sandbox profiles under `%LOCALAPPDATA%\sbx-ph` (~22 MB per devenv session; `sbx rm --all` with that `SBX_DATA` removes them).

## Total budget estimate

- Build: spec + tests + switch ~1 h; DLL + build script ~2 h; package and install ~15 min. Box: 4 h.
- Runs: 43 runs. Pipe probes ~1 min each (10 min); `msbuild /m:2` ~1 min each, baseline 2.5 min (13 min); `/m:1` timing + start overhead (8 min); devenv `vs-cpp-sln` ~2 min each (6 min); k2fem ~5 min clean + 4 × ~1.5 min (11 min). ~50 min if nothing hangs; worst case, every hook build hanging to its timeout, ~2 h.
- Total: ~5 h expected, ~7 h worst case.

## What counts as an answer — committed before any data is seen

- Moot if: any baseline re-run passes (pipe-connect pass rate > 0, or `msbuild /m:2` passes) — the bug is gone on this machine; stop and report.
- Yes if all hold:
  - pipe-connect pass rate, hook: 9 / 9.
  - build outcome, hook: `msbuild /m:2` 5 / 5 pass with MSBuild connect failures = 0 in every run; devenv `vs-cpp-sln` 3 / 3 pass; k2fem 5 / 5 pass (clean, no changes ×2, incremental ×2), the incremental runs recompiling only the touched files plus relinks.
  - hook activity shows the hook installed and waits rewritten in `MSBuild.exe` (every hook run) and `devenv.exe` (devenv runs).
  - host-hook matches host-off: same pass rate and build outcome, and every host-hook process logs `inactive`.
  - managed start overhead ≤ 100 ms and build time overhead ≤ 10 %.
- Partial (MSBuild only) if: the pipe and `msbuild /m:2` conditions hold but a devenv or k2fem run fails for a cause other than the pipe connect (e.g. `C1902`, ServiceHub, a modal dialog). Record the cause.
- No if any holds:
  - hook activity shows no DLL loaded in `MSBuild.exe` inside the sandbox — the CLR doesn't load profilers there.
  - the DLL loads and hooks, but pipe-connect pass rate < 9 / 9, or any `msbuild /m:2` hook run hangs or has a connect failure.
  - host-hook differs from host-off in any outcome.
  - managed start overhead > 100 ms or build time overhead > 10 %.
  - the stop rule fires (EDR block / quarantine).

## Risks — to repeat in the results

- Detection: loading a DLL through `COR_PROFILER` is MITRE ATT&CK [T1574.012](https://attack.mitre.org/techniques/T1574/012) (Hijack Execution Flow: COR_PROFILER). EDR on company machines may flag or block it. Clear with IT before anyone else uses it.
- One profiler per process: the switch conflicts with coverage tools, profilers and some debuggers inside the sandbox.
- Maintenance: native hooking code, two bitnesses, a third-party library. Kept behind a switch so it can be dropped once Microsoft fixes `WaitNamedPipe` in process containers.

## Out of scope

- `mspdbsrv` / RPC failure (`/FS`, `/MP` + `/Zi` → `C1902`) — different API; the step-6.7 fallback only routes around it.
- Per-session `Packages\sandbox.{GUID}\AC` folders and devenv's per-session cold start.
- .NET (CoreCLR) processes: `CORECLR_*` variables, .NET ServiceHub hosts, `dotnet` tools — noted under Procedure readings, not covered.
- ARM64 build of the DLL; VS 2026; machines other than this VM; other EDR products.
- User docs; a release decision. A yes means "works here", not "safe to ship".
