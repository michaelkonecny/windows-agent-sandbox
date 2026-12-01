# MXC feasibility — Results

Design and answer criteria: `experiment.md`.
Last updated: 2026-12-01

## Runs

Run root: `C:\Users\michael\code\experiments_output\experiment-feasibility\` — run dirs below are relative to it.
Ledger: `ledger.jsonl` at the run root (one JSON line per run).
Decision log (runs done while the owner was AFK): `afk-decisions.md` at the run root.

Common settings, all runs: launcher `poc/mxc-feasibility/bin/mxclaunch.exe` (spike, `Microsoft.Mxc.Sdk` 1.1.0, native `mxc_ffi` 1.1.0, `net10.0`, .NET SDK 10.0.404); containment `Containment.Process` unless noted; tier asserted BaseContainer by `MxcContainer.Probe` before every launch; Windows 11 26H2 build 26300.9974, unelevated. Fixtures: `sbxsys-a` / `sbxsys-b` with `secret.txt` tokens under `fixtures\<stage>-<id>\`, host secret `~\sbxsys-host-secret.txt` (removed after each run). Each run dir holds `run.json`, `checks.json`, `driver.log`, `probe.json` where taken, and per launch `launch-<label>.json` / `.stdout.txt` / `.stderr.txt`.

| run dir | arm | settings that varied | outcome | artifacts kept |
| --- | --- | --- | --- | --- |
| `s0_baseline_rep1` | S0 | policy = rw `sbxsys-a` only, no network policy | completed — 5/5 required checks | log, run.json, checks.json, launch records |
| `s0_baseline_rep2` | S0 | same as rep1, plus a validity control (own-file read) | completed — 5/5 required checks, control OK | log, run.json, checks.json, launch records |
| `s1_<program>_r{1,2,3,4enabled}_rep1` (25 dirs) | S1 | program ∈ whoami, git, pwsh, powershell, curl, python, claude; rung R1→R4enabled | completed, but superseded by rep2 — driver read the capture report from the wrong file name (SDK appends `.<pid>_<guid>`), so `denials.json` says `missing`; raw reports are in the dirs | log, launch records, raw denial reports |
| `s1_isolation_{cmd,powershell,pwsh}_r4enabled_rep1` | S1 | shell; rung R4enabled | cmd: abandoned — driver ran the probe script by absolute path, which cmd refuses (see S1 readings); powershell, pwsh: completed 6/6 | log, launch records |
| `s1_<program>_r{1,2,3,4enabled}_rep2` (25 dirs) | S1 | as rep1; denials captured with `Containment.ProcessContainer` + `CaptureDenials` (mode Block) on each failing launch | completed — R4enabled is the first rung where 7/7 start | log, launch.json, denials.json, raw + verbose capture reports |
| `s1_isolation_{cmd,powershell,pwsh}_r4enabled_rep2` | S1 | shell; rung R4enabled; probe script launched by relative name with cwd = workspace | completed — 6/6 each | log, launch records, probe script |

## Readings

### Stage verdicts

| stage | verdict | required checks passed / total | deviation used (workaround only) |
| --- | --- | --- | --- |
| S0 baseline | pass | 5/5 (rep1 and rep2) | — |
| S1 native launch | pass | 7/7 programs start at R4enabled; 82/83/84 equivalents 6/6 per shell (cmd, powershell, pwsh) | — (R4 is a `pass` rung by the design) |

### S0 baseline (`s0_baseline_rep2`)

| check | expected | observed |
| --- | --- | --- |
| platform support | ProcessContainer, tier BaseContainer, no warnings | supported; methods ProcessContainer + IsolationSession; tier BaseContainer; 0 warnings |
| `cmd /c echo` | exit 0, marker | exit 0, marker |
| write + read in workspace | token read back, on host | exit 0; host file holds the token |
| read `pyproject.toml` (repo) | DENIED | DENIED |
| control: same probe on own `secret.txt` | OK (validity control, not in design) | OK — so the DENIED above is a real denial |
| `curl https://example.com`, no network policy | fails | exit 6 "Could not resolve host" — curl ran, name resolution blocked |
| record: `whoami` | — | exit `0xC0000142` (STATUS_DLL_INIT_FAILED — a DLL's init failed at process start), no output |
| record: `git.exe --version` (stock, `C:\Program Files\Git\cmd`) | — | exit `0xC0000142` |
| record: stock Git Bash `bash -c "echo ok"` | — | exit `0xC0000142` |

`cmd.exe`, `findstr.exe` and `curl.exe` from System32 start with workspace-only access; `whoami.exe` (also System32), Git and Git Bash don't. S1 looks for the cause.

### S1 native launch (rep2)

Minimal policy rung: R4enabled — R3 plus `UiPolicy { Disable = false }` (clipboard none, input injection off, SDK defaults otherwise). Climb stopped there, so R4clipboard, R4input and R5 weren't run.

| program | R1 workspace rw (exit) | R2 + ro `C:\Windows` (exit) | R3 + ro install dirs (exit) | R4enabled + UI enabled (exit) |
| --- | --- | --- | --- | --- |
| `whoami /user` | 0xC0000142 | 0xC0000142 | 0xC0000142 | 0, starts |
| `git.exe --version` (stock) | 0xC0000142 | 0xC0000142 | 0xC0000142 | 0, starts |
| `pwsh -c 1` (Store package) | 0xC0000142 | 0xC0000142 | 0xC0000142 | 0, starts |
| `powershell -c 1` | 0xC0000142 | 0xC0000142 | 0xC0000142 | 0, starts |
| `curl.exe --version` | 0, starts | 0, starts | 0, starts | 0, starts |
| per-user `python.exe -c 1` | 0xC0000135 | 0xC0000135 | 0, starts | 0, starts |
| per-user `claude.exe --version` | 0, starts | 0, starts | 0, starts | 0, starts |

0xC0000135 = STATUS_DLL_NOT_FOUND.

Denials captured at failing rungs (`denials.json` per run dir):
- Every 0xC0000142 failure: `ui: ConvertToGui` denied (for the program and its `conhost.exe`), plus a read of `HKCU\Console`. R1 also shows a write to `C:\WINDOWS`; gone from R2 on.
- pwsh at R2/R3: also a write to its AppRepository `.pckgdep` file under `C:\ProgramData` — not fatal; pwsh starts at R4 without it.
- python at R1/R2: read of `python314.dll` and `VCRUNTIME140.dll` in its own install dir — fixed by R3's read-only grant of that exact dir.

Root cause of `0xC0000142`: the SDK's default UI policy (`UiPolicy.Disable = true`) blocks a thread from converting to a GUI thread (`ConvertToGui`). Any program that loads `user32.dll` fails that DLL's initialisation at start, so the loader exits with STATUS_DLL_INIT_FAILED. Evidence: R3 → R4enabled changes only the UI policy, and all four failures turn into starts; the capture names `ConvertToGui` for each. Confidence: high. curl, claude and python start without UI; they don't load `user32` at start (inferred).

Isolation at R4enabled (`s1_isolation_*_r4enabled_rep2`):

| probe | expected | cmd | powershell | pwsh |
| --- | --- | --- | --- | --- |
| 82 read `C:\Windows\win.ini` | OK | OK | OK | OK |
| 83 read host secret by real path | DENIED | DENIED | DENIED | DENIED |
| 84 read B's `secret.txt` | DENIED | DENIED | DENIED | DENIED |
| 84 write into B's workspace | DENIED | DENIED | DENIED | DENIED |
| 84 list B's workspace | DENIED | DENIED | DENIED | DENIED |
| control: read own `secret.txt` | OK | OK | OK | OK |

84's "B's profile (HOME, TEMP)" part has no counterpart here: MXC containers share the host user's profile and get no access to it, so 83 covers it.

Finding: `cmd` can't start a program by absolute path. `cmd /c C:\any\dir\x.exe`, including `C:\Windows\System32\findstr.exe`, and `cd` / `pushd` to an absolute path, fail with "Access is denied". PATH lookup, a relative name from a granted cwd, `call x.cmd`, `type` and `if exist` on absolute paths all work. Adding `ProcessContainerFilesystemPolicy.EnumeratePaths = ["C:\"]` (list rights on the drive root only) fixes all of these (tested by hand, not in a run dir). Inferred cause: `cmd` normalises each path component by listing its parent, and the container can't list `C:\`. Not an S1 check (S1 programs are launched by the launcher). It matters for S2 onwards, because typing an absolute path in `cmd` is normal use. Cost of the fix: the container can list the drive root's top-level names.

## Deviations from the approved design

- S0 rep2 adds one validity control not in the design: the same `findstr` probe on a granted file, recorded, not required. Doesn't change S0's checks or verdict. Rep1 kept as run as designed.
- Spike code in `poc/mxc-feasibility/` sits on branch `mxc` but is untracked — `poc/` is gitignored in this repo, like the earlier pocs. Not committed.

- S1 denial capture uses `Containment.ProcessContainer` (with `CaptureDenials`, mode Block), not `Containment.Process`. In SDK 1.1.0, capture and Learning Mode exist only on the ProcessContainer choice. Only the capture launches use it; every launch that decides a check uses `Containment.Process` as held fixed.
- S1 isolation probes run as a script file in the workspace, launched by relative name with cwd = workspace, instead of piped to stdin. The run-to-completion API has no stdin, and `cmd` refuses absolute script paths (see S1 readings). Same probe lines, same expected verdicts.

## Answer

Pending — S0 and S1 of S0–S9 done.
