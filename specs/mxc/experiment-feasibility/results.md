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
| `s2_cmd_rep1` | S2 | shell=cmd; S1 rung, cwd = workspace; 103 via `ping -t` as in the system test | completed — 4/8: 102 (Tab completion) and 103 ×3 (`ping` can't run in the container) fail | log, session transcripts (.txt + raw), timing.json |
| `s2_pwsh_rep1` | S2 | shell=pwsh; as cmd rep1 | completed — 0/8, every launch refused with error 5 because the harness runs inside a Job Object (see S2 readings) | log, session transcripts |
| `s2_{cmd,pwsh}_rep2` | S2 | 103 via `timeout /t 600 /nobreak`; pwsh hosted without the harness's job | completed — cmd 7/8 (102); pwsh 5/8 (100, 102: PSReadLine history error; 104: false negative of the copied regex) | log, transcripts, timing.json |
| `s2_{cmd,pwsh}_rep3` | S2 | as rep2, colour check fixed | completed — cmd 7/8 (102 Tab completion); pwsh 6/8 (100, 102: PSReadLine history error) | log, transcripts, timing.json |
| `s2_{cmd,pwsh}_enumroot-psrl_rep1` + `s2_isolation_{cmd,pwsh}_enumroot-psrl_rep1` | S2 | + `EnumeratePaths=[C:\]`; pwsh `-NoExit -Command "Set-PSReadLineOption -HistorySaveStyle SaveNothing"` | completed — 8/8 each; isolation 5/6: listing B's workspace OK (83 and 84's read/write probes DENIED) | log, transcripts, timing.json, probe records |
| `s2_{cmd,pwsh}_enumroot-denyusers-psrl_rep1` + `s2_isolation_{cmd,pwsh}_enumroot-denyusers-psrl_rep1` | S2 | as above + `DeniedPaths=[C:\Users]` (workspace and per-user tool grants are more specific and still apply) | completed — 8/8 each; isolation 6/6 incl. listing B DENIED | log, transcripts, timing.json, probe records |

## Readings

### Stage verdicts

| stage | verdict | required checks passed / total | deviation used (workaround only) |
| --- | --- | --- | --- |
| S0 baseline | pass | 5/5 (rep1 and rep2) | — |
| S1 native launch | pass | 7/7 programs start at R4enabled; 82/83/84 equivalents 6/6 per shell (cmd, powershell, pwsh) | — (R4 is a `pass` rung by the design) |
| S2 console handoff | workaround | 8/8 per shell (cmd, pwsh) under the workaround; plain: cmd 7/8, pwsh 6/8 | `EnumeratePaths=[C:\]` + `DeniedPaths=[C:\Users]` (list rights on the drive tree except the user profiles); pwsh started with PSReadLine history saving off |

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

Finding: `cmd` can't start a program by absolute path. `cmd /c C:\any\dir\x.exe`, including `C:\Windows\System32\findstr.exe`, and `cd` / `pushd` to an absolute path, fail with "Access is denied". PATH lookup, a relative name from a granted cwd, `call x.cmd`, `type` and `if exist` on absolute paths all work. Adding `ProcessContainerFilesystemPolicy.EnumeratePaths = ["C:\"]` (list rights on the drive root only) fixes all of these (tested by hand, not in a run dir). Inferred cause: `cmd` normalises each path component by listing its parent, and the container can't list `C:\`. Not an S1 check (S1 programs are launched by the launcher). It matters for S2 onwards, because typing an absolute path in `cmd` is normal use. Correction from S2: an `EnumeratePaths` grant applies to the whole tree below it, not just the root (see S2).

### S2 console handoff

Harness: `tests/system/console.py` ConsoleSession hosting `cmd`; the driver types `mxclaunch shell <policy> -- <shell>`, which calls `SpawnWithExtendedOptions` with `SpawnStdio.Inherit`.

| check (system test equivalent) | cmd, plain (`rep3`) | pwsh, plain (`rep3`) | cmd, workaround (`enumroot-denyusers-psrl`) | pwsh, workaround (`enumroot-denyusers-psrl`) |
| --- | --- | --- | --- | --- |
| 100 prompt, output, `exit 3` → host `%errorlevel%` 3 | pass | fail — output garbled after PSReadLine error | pass | pass |
| 102 echo before Enter, Backspace, Up, Tab completes `C:\Win` | fail — Tab can't list `C:\` | fail — as 100 | pass | pass |
| 103 Ctrl+C stops a running child, session survives (3 repeats) | 3/3 | 3/3 | 3/3 | 3/3 |
| 104 colour escape reaches host intact | pass (`ESC[31m`) | pass (`ESC[38;5;9m`) | pass | pass |
| 105 resize to 150 cols reported inside | pass | pass | pass | pass |
| 106 host console modes restored after exit | pass | pass | pass | pass |
| required checks passed / 8 | 7 | 6 | 8 | 8 |

Isolation under the workaround policy (`s2_isolation_*_enumroot-denyusers-psrl_rep1`), cmd and pwsh alike: 82 OK, 83 DENIED, 84 read / write / list of B DENIED, own read OK. With `EnumeratePaths=[C:\]` alone (`enumroot-psrl`), listing B's workspace was OK: file names anywhere on the drive become visible, contents stay DENIED. Adding `DeniedPaths=[C:\Users]` closes that, and more specific grants (workspace read-write, per-user tool dirs read-only) still win over the deny.

Time to prompt (Enter on the launch line → `SBX>` on screen; `timing.json` per run dir):

| shell | median of 5 launches (ms), per run | flag (> 3 s) |
| --- | --- | --- |
| cmd | 507 (rep1), 510 (rep2), 478 (rep3), 492 (enumroot-psrl), 492 (enumroot-denyusers-psrl) | no |
| pwsh | 1800 (rep2), 1830 (rep3), 1830 (enumroot-psrl), 1777 (enumroot-denyusers-psrl) | no |

Spread within each run of 5 is under ±40 ms. pwsh is the Store-packaged 7.7.0; its start time outside MXC wasn't measured, so the MXC share of the 1.8 s is unknown.

Findings:
- MXC can't start a Store-packaged exe (pwsh from `C:\Program Files\WindowsApps`) as the container's root process when the launcher runs inside any Job Object: `CreateProcessW(PROC_THREAD_ATTRIBUTE_SECURITY_ENVIRONMENT)` fails with error 5. `JOB_OBJECT_LIMIT_BREAKAWAY_OK` / `SILENT_BREAKAWAY_OK` on the job don't help. The same pwsh in the same job without MXC runs, and inbox `powershell.exe` runs under MXC in a job. ConsoleSession puts its hosted cmd in a kill-on-close job, so pwsh runs used a ConsoleSession with the job assignment skipped (see Deviations). Spec impact: if `sbx` can be launched from inside a job (some terminals, CI, agent hosts), it needs a non-packaged pwsh. Which terminals use jobs wasn't checked.
- PSReadLine (pwsh's line editor) keeps history at `[Environment]::GetFolderPath(ApplicationData)`, i.e. the host user's real `%APPDATA%`, and setting `APPDATA` in the container's environment doesn't move it. The container can't write there, so pwsh prints an error once per session and garbles the next line. Fixed by launch arguments, not by a grant: giving the container the host's history file would leak the user's command history.
- `ping` can't run in the container, even with network policy `all`: "Unable to contact IP driver. General failure." (ICMP isn't reachable from the AppContainer). 103 uses `timeout /t 600 /nobreak` instead.
- The colour check copied from `tests/system/test_sys_console.py` (test 104) reads pwsh's `ESC[m ESC[38;5;9m COLOURTEST` as "no colour": the regex anchors on the first SGR escape in the run and the overlapping red one is never tried. The system suite probably has the same false negative for pwsh (not checked against the current engine).

## Deviations from the approved design

- S0 rep2 adds one validity control not in the design: the same `findstr` probe on a granted file, recorded, not required. Doesn't change S0's checks or verdict. Rep1 kept as run as designed.
- Spike code in `poc/mxc-feasibility/` sits on branch `mxc` but is untracked — `poc/` is gitignored in this repo, like the earlier pocs. Not committed.

- S1 denial capture uses `Containment.ProcessContainer` (with `CaptureDenials`, mode Block), not `Containment.Process`. In SDK 1.1.0, capture and Learning Mode exist only on the ProcessContainer choice. Only the capture launches use it; every launch that decides a check uses `Containment.Process` as held fixed.
- S1 isolation probes run as a script file in the workspace, launched by relative name with cwd = workspace, instead of piped to stdin. The run-to-completion API has no stdin, and `cmd` refuses absolute script paths (see S1 readings). Same probe lines, same expected verdicts.

- S2 103 uses `timeout /t 600 /nobreak` as the long-running command instead of `ping -t 127.0.0.1`: ping can't run in the container at all (finding above). Ctrl+C still has to stop a running native child and leave the session alive. From rep2 on.
- S2 pwsh runs (rep2 on) host the outer cmd in a ConsoleSession with its Job Object assignment skipped. Cleanup is then `taskkill /T` on the hosted cmd. With the job, MXC refuses to start Store-packaged pwsh (finding above): an artifact of the test harness, not of a console. cmd runs keep the stock ConsoleSession.
- S2 104's colour check examines every SGR escape before the marker instead of the system test's single regex, which gave a false negative for pwsh. From rep3 on.
- Launcher fix between S2 rep1 and rep2: the command after `--` keeps its quotes (one argument → verbatim; several → raw command-line text). Before, typed commands lost quotes around paths with spaces. S0/S1 always passed one argument, so they're unaffected.

## Answer

Pending — S0–S2 of S0–S9 done.
