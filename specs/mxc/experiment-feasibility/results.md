# MXC feasibility — Results

Design and answer criteria: `experiment.md`.
Last updated: 2026-12-02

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
| `s2_{cmd,pwsh}_enumroot-denyusers-psrl_rep1` + `s2_isolation_{cmd,pwsh}_enumroot-denyusers-psrl_rep1` | S2 | as above + `DeniedPaths=[C:\Users]` (workspace and per-user tool grants are more specific and still apply) | completed — 8/8 each; isolation 6/6 incl. listing B DENIED. Not carried forward: the deny breaks MSBuild in S3 | log, transcripts, timing.json, probe records |
| `s3_{msvc,python,dotnet,gui,loopback}_rep1` | S3 | plain: S1 rung + ro `C:\Program Files (x86)\Microsoft Visual Studio`, `C:\Program Files (x86)\Windows Kits`, `C:\Program Files\dotnet`; cwd = sample dir | completed — msvc 0/1 (VsDevCmd: cmd absolute paths), python 1/2 (driver bug: relative program path), dotnet 0/2 (first-run sentinel in host profile), gui 2/6, loopback 1/2 (inside blocked) | logs, launch records, msbuild logs, timing.json, screenshot |
| `s3_*_enumroot-denyusers-home_rep1` | S3 | + `EnumeratePaths=[C:\]`, `DeniedPaths=[C:\Users]`, per-container home (env vars → a rw dir), host loopback ingress for the inside check | completed — python 2/2, dotnet 2/2, loopback 2/2, gui 2/6, msvc 0/1 (MSBuild temp dir under the AppContainer's own folder: missing) | as above |
| `s3_msvc_enumroot-denyusers-home-actemp_rep1`, `_rep2` | S3 | + container creates its AppContainer temp dir before msbuild | completed — 0/1: rep1 path over MAX_PATH (home nested too deep); rep2 FileTracker `GetShortPathName` denied (the `C:\Users` deny blocks listing an ancestor) | logs, msbuild logs |
| `s3_msvc_enumroot-home-actemp_rep1` | S3 | `EnumeratePaths=[C:\]` (no deny), short home with non-standard layout, AC temp pre-created | completed — 1/2: clean build OK; incremental fails (FileTracker IndexOutOfRange: `LocalApplicationData` resolved to "") | logs, msbuild logs, timing.json |
| `s3_msvc_enumroot-home-actemp_rep2`, `_rep3`; `s3_{python,dotnet,gui,loopback}_enumroot-home-actemp_rep1`; `s3_isolation_{cmd,pwsh}_enumroot-home-actemp_rep1` | S3 | final S3 policy: S1 rung + toolchains + `EnumeratePaths=[C:\]` + per-container home with standard profile layout + AC temp pre-created (msvc) + host loopback ingress (loopback) | completed — msvc 2/2 (both reps), python 2/2, dotnet 2/2, loopback 2/2, gui 2/6 (screenshot, clipboard ×2, input not evaluable: see S3 readings); isolation 5/6 per shell (83 and 84 read/write DENIED; listing B OK) | logs, launch records, msbuild logs, timing.json, screenshot BMP, gui-result.txt |
| `s3_gui_enumroot-home-actemp_rep2` | S3 GUI | final S3 policy, unchanged; owner at an unlocked, visible desktop (rep1 ran in an idle remote session) | completed — 6/6 required: window, screenshot (387 colours), clipboard host → app and app → host, `SendInput` into own text box, exit 0; build OK | log, launch records, screenshot BMP, gui-result.txt |
| (not run) | S3 Fortran | oneAPI not installed at S3 start | not run, as the design allows | — |
| `s4_gitbash_{start,git}_stockdll_rep1` | S4 control | stock PortableGit 2.56.1 `msys-2.0.dll`, final S3 policy, `bin\bash.exe` | completed — 0/1 each: `NtCreateDirectoryObject(\BaseNamedObjects\msys-2.0S5-…): 0xC0000022`, exit 0xC0000142 (matches research.md) | log, launch records |
| `s4_gitbash_start_rep1`, `s4_gitbash_git_rep1` | S4 | patched DLL (#148 @ `684e544`), `bin\bash.exe` (Git's launcher stub) | start 1/1; git 0/1 — fork fails "unable to map fork executable at parent address, Win32 error 123" | log, launch records |
| `s4_gitbash_start_rep2`, `s4_gitbash_git_rep2` | S4 | `usr\bin\bash.exe --login` via `cmd` that first creates the AppContainer temp dir; `CHERE_INVOKING=1`; PortableGit `post-install.bat` run once on the host | completed — start 1/1, git 1/1 | log, launch records |
| `s4_gitbash_fork_rep1` | S4 | as rep2; 5 patterns × 300 iterations in one container | completed — 5/5, 300/300 each, 147 s | log, fork.log (1500 lines) |
| `s4_git-bash_rep1` | S4 interactive | S2 harness, launch line contained an unescaped `&&` | abandoned — harness bug: the host cmd split the typed line and ran bash on the host, not in the container; its 102–105 results and 2.5 s time to prompt are invalid | log, transcripts (kept as evidence) |
| `s4_git-bash_ptybridge_rep1` | S4 interactive | `--pty-bridge` launcher mode + `ptybridge.exe` (own Cygwin pty helper), launcher attached to ConPTY during spawn | completed — 2/6 (102, 105 pass; 103 ×3, 104 never reach a prompt); time to prompt: first launch hung, loop stopped | log, transcripts |
| `s4_isolation_git-bash_ptybridge_rep1` | S4 | isolation re-check | abandoned — driver has no git-bash probe runner (KeyError); dir holds only run.json | run.json |
| `s4_git-bash_ptybridge-fixed_rep1`, `_rep2` (first two attempts) | S4 interactive | launcher fix 1 (streams taken before `Wait()`); then ptybridge child-exit watch | completed — 0/6 each: every session reached `SBX>` and the checks' interactive parts worked, but the launcher never returned after `exit` | log, transcripts |
| `s4_git-bash_ptybridge-fixed_rep3`, `_rep4` | S4 interactive | + launcher fix 2 (console handles not closed under a pending read); launcher build `bin-dev\mxclaunch.exe` (`bin\` held by S9's run) | completed — 6/6 each; time to prompt median 2611 / 2589 ms | log, transcripts, timing.json |
| `s4_isolation_git-bash_ptybridge-fixed_rep1` | S4 | git-bash probes via the S4 launch, S4 policy | completed — 6/6 (83, 84 read/write DENIED; listing B OK, as in S3) | log, launch record |
| diagnostics (no run dirs) | S1–S4 | see `diagnostics.md` and `diag-scripts\` at the run root | investigations behind the findings below, not design checks | scripts, printed results, `s4-conpty-strace.txt` |
| `s5_cmd_none_rep1`, `s5_cmd_{claude-api-only,all}_rep1` | S5 | cmd; first attempt | none: completed 3/3; claude-api-only, all: abandoned — launcher rejected by the SDK (`networkProxy requires network.ingress.default='allow'`) | log, launch records, `s5-proxy-635b5e.log` |
| `s5_cmd_{claude-api-only,all}_rep2` | S5 | + ingress default allow | abandoned — SDK: proxy without `allowedProxyPeer` requires `ingress.hostLoopback='allow'` | log, launch records |
| `s5_cmd_{claude-api-only,all}_rep3` | S5 | + host loopback ingress | completed — 6/6, 3/3 | log, launch records, `s5-proxy-0134a8.log` |
| `s5_{cmd,pwsh}_{none,claude-api-only,all}_rep*` (latest rep per shell/preset; proxy log `s5-proxy-646652.log`) | S5 | final: S3 policy + `--net none` (none) or `--net proxy:<port>` + ingress default allow + host loopback ingress; container root process in a named job registered with `sbx/proxy.py` (unchanged, in-process) | completed — cmd 3/3, 6/6, 3/3; pwsh 4/4, 8/8, 3/3 | log, launch records, probe scripts, proxy log |
| `s6_ssh_{direct,proxycommand}_rep1` | S6 | first attempt | abandoned — direct: SDK rejects egress allow rules alongside `networkProxy`; proxycommand: wrong `connect.exe` path (driver) | log, launch records |
| `s6_ssh_direct_rep2` | S6 | container without the proxy: egress deny + allow `140.82.121.4:22` (github.com resolved on host), `HostKeyAlias=github.com` | completed — 1/1 ("Permission denied (publickey)") | log, launch record |
| `s6_ssh_proxycommand_rep2` | S6 | preset all via proxy; `ProxyCommand` = Git's `ucrt64\bin\connect.exe -H 127.0.0.1:<proxy>` | completed — 1/1; proxy log: tunnel github.com:22 | log, launch record, `s6-proxy-1ba4ed.log` |
| `s6_pip_rep1` | S6 | preset all via proxy | completed — 2/2; hosts pypi.org, files.pythonhosted.org, example.com | log, launch records, `s6-proxy-3f5b8e.log` |
| `s6_nuget_rep1` | S6 | preset all via proxy | completed — 1/2: `dotnet new xunit` + restore OK; `dotnet test` aborted (vstest.console can't reach testhost over loopback: see S6 readings); hosts api.nuget.org, crl3/ocsp.digicert.com, www.microsoft.com | log, launch records, `s6-proxy-aba5bc.log` |
| `s6_playwright_rep1` | S6 | preset all via proxy | completed — 1/3: `pip install playwright` OK; `playwright install chromium` fails (Node temp dir = missing AppContainer temp); runs time out | log, launch records |
| `s6_{nuget,playwright}_all-noproxy_rep1` | S6 | preset all as plain egress allow (no proxy) + host loopback ingress; Playwright with AC temp pre-create | completed — nuget 2/2 (1 test passed); playwright 3/3, default Chromium sandbox (no `--no-sandbox`). No proxy, so no host log | log, launch records, `hosts.json` (empty) |
| `s7_tui_rep1`, `s7_print_rep1` | S7 | claude.exe 2.1.333; claude-api-only via proxy; rw `~\.claude` + `~\.claude.json`; `CLAUDE_CONFIG_DIR`; `CLAUDE_CODE_GIT_BASH_PATH=…\usr\bin\bash.exe`; AC temp pre-create; fixture repo initialised on host | tui: completed 0/1 — "Unable to connect to Anthropic services: platform.claude.com ERR_PROXY_TUNNEL" (not in the allowlist); print: completed 2/3 as scored then — the driver demanded the `git status` call itself succeed; re-scored to the design's wording (any Bash call succeeded) → 3/3 (see Deviations) | log, transcript.jsonl, tool_calls.json, session, `s7-proxy-3e46db.log` |
| `s7_tui_allow-platform_rep1`–`rep4` | S7 | + `platform.claude.com` added to claude-api-only | completed, 0/1 each, driver fixes between reps: rep1 waited for a footer text 2.1.333 doesn't show (first-run theme screen); rep2/rep3 Enter answered "No" on folder trust; rep4 reached the input prompt but the marker regex was still wrong | log, sessions |
| `s7_tui_allow-platform_rep5`, `s7_print_allow-platform_rep1` | S7 | final S7 setup (as above + platform.claude.com) | completed — tui 1/1 (input prompt 10.6 s after launch, after 2 onboarding screens); print 3/3 | log, sessions, transcript.jsonl, tool_calls.json, `s7-proxy-*.log` |
| `s8_stop_rep1`, `s8_stop_shell-inherit_rep1`, `s8_stop_shell-ptybridge_rep1` | S8 stop (78) | launcher verb run / shell (inherit) / shell `--pty-bridge`; container: cmd + background and foreground python sleepers | completed — 1/1 each: all tagged container processes gone 1.1–1.3 s after `taskkill /F` of the launcher | log, launch records |
| `s8_{cmd,pwsh}_rep1` | S8 | A probes while B runs a sleeper; final S3 policy | completed — cmd 20/24, pwsh 21/24; failures from a driver bug: A and B were given the same per-container home dir | log, probe scripts, launch records |
| `s8_{cmd,pwsh}_rep2` | S8 | one home per workspace | completed — pwsh 24/24; cmd 23/24 (98: write into `%TEMP%` fails; TEMP = the AppContainer temp dir, not created) | as above |
| `s8_{cmd,pwsh}_actemp_rep1` | S8 | + AC temp pre-create before the probe shell | cmd: completed 24/24; pwsh: abandoned — wrapping pwsh's `-File "…"` in `cmd /c` broke its quoting (driver), 3/24 | as above |
| `s9_heartbeat_rep1` | S9 smoke | 0.05 h (3 min), cmd shell in the S2 harness, no container timeout, python heartbeat every 60 s | completed — smoke only (3 heartbeats, max gap 60 s); not the 8 h check | log, heartbeat.log, session |
| `s9_heartbeat_rep2` | S9 | 8 h, same setup; started 17:25 on 2026-12-01 | abandoned at 23:50 (stopped by hand, owner's decision) — can't meet the gap criterion: the whole VM was paused twice (Windows clock jumped 16:46→17:18 and 18:18→18:57 UTC; Kernel-General event 1, "power source change" at the second resume), then three more times with rep3 (below). Heartbeat gaps 2162 s and 2427 s match. Container and heartbeat survived every pause and resumed unaided: 252 lines at stop | log, `heartbeat-at-stop.log` (no checks.json: stopped before the driver's end) |
| `s9_heartbeat_rep3` | S9 | 8 h, same setup; started 19:24 on 2026-12-01 | abandoned at 23:50 (stopped by hand, owner's decision) — can't meet the gap criterion either: three more VM pauses at 22:45–22:48, 22:48–23:19 and 23:19–23:46 local time (Kernel-General event 1 clock jumps of 2.6, 31.5 and 26.4 min). Heartbeat resumed after each: 209 lines at stop. Console log `s9-8h-console-rep3.log` | log, `heartbeat-at-stop.log` (no checks.json) |
| `s9_close_conpty_rep1` | S9 console close | launcher in a pseudo console (S2 harness, no kill-on-close job); container `cmd` + background python heartbeat every 5 s; `ClosePseudoConsole` (what a terminal does when its tab or window closes); watched 120 s; launcher rebuilt into `bin\` with the S4 fixes | completed — record only (see S9 readings) | log, timeline.json, close-heartbeat.log, session text |
| `s9_close_conhost_rep1` | S9 console close | launcher in a classic conhost window; `WM_CLOSE` to that window (the X button) | abandoned — driver bug: `cmd /k "start "" /b …"` quoting never started the heartbeat; cmd and launcher did die on close | log, timeline.json |
| `s9_close_conhost_rep2` | S9 console close | as rep1, heartbeat started from a batch file | completed — record only (see S9 readings) | log, timeline.json, close-heartbeat.log |
| `s9_heartbeat_rep4` | S9 | 8 h, same setup as rep2, launcher rebuilt into `bin\`; started 23:59 on 2026-12-01; owner keeps the host notebook awake | completed — 2/2: 480 heartbeat lines (≥ 475), largest gap 61 s (≤ 180 s); no clock jumps (Kernel-General event 1) during the run; ended 07:59:34 | log, heartbeat.log, session text, checks.json |
| `s5_pwsh_96_rep1` | S5 optional 96 | claude-api-only container sends register/stop to the proxy control port | completed — control port unreachable from the container (WSAEACCES); example.com still refused; proxy still serving | log, launch record, `s5-proxy-96-*.log` |

## Readings

### Stage verdicts

| stage | verdict | required checks passed / total | deviation used (workaround only) |
| --- | --- | --- | --- |
| S0 baseline | pass | 5/5 (rep1 and rep2) | — |
| S1 native launch | pass | 7/7 programs start at R4enabled; 82/83/84 equivalents 6/6 per shell (cmd, powershell, pwsh) | — (R4 is a `pass` rung by the design) |
| S2 console handoff | workaround | 8/8 per shell (cmd, pwsh) under the workaround; plain: cmd 7/8, pwsh 6/8 | `EnumeratePaths=[C:\]` (list rights on the whole drive tree; run `enumroot-psrl`); pwsh started with PSReadLine history saving off. The tighter `+ DeniedPaths=[C:\Users]` also passes S2 but breaks MSBuild in S3, so it isn't the policy carried forward |
| S4 patched Git Bash | workaround | bash starts 1/1, fork 5/5 patterns at 300/300, git workflow 1/1, interactive 102–105 6/6 (two reps); isolation 6/6 | `usr\bin\bash.exe --login` instead of Git's `bin\bash.exe` stub; AppContainer temp dir pre-created; `post-install.bat` run at install time; interactive bash on a Cygwin pty: own `ptybridge.exe` in the bundle + launcher `--pty-bridge` relaying the host console (raw VT) over pipes. About 5 h of the 8 h timebox used |
| S5 network presets | pass | cmd 12/12, pwsh 15/15 (88, 89, 90, 91, 92, 136, 137, 138 equivalents); optional 96 holds | — (ingress settings below are what the SDK requires for any proxy, not a deviation from the design's setup) |
| S6 online workloads | workaround | pip 2/2, NuGet + `dotnet test` 2/2, Playwright 3/3, SSH 1/1 per route | NuGet and Playwright pass only with preset all as plain egress allow (no proxy), because the proxied setup blocks loopback between processes of one container; Playwright needs the AC temp pre-create; ssh uses `StrictHostKeyChecking=accept-new` with a per-container known_hosts |
| S7 Claude Code | workaround | TUI 1/1, `claude -p` 3/3 | `platform.claude.com` added to claude-api-only; Claude config via `CLAUDE_CONFIG_DIR` + rw `~\.claude`; Bash tool on the patched `usr\bin\bash.exe`; AC temp pre-create |
| S8 isolation parity | workaround | cmd 24/24 (`actemp`), pwsh 24/24 (`rep2`); stop 1/1 in all three launch modes | per-container home dirs (as S3); cmd needs the AC temp pre-create for writes into `%TEMP%` (98) |
| S3 offline workloads | workaround | msvc 2/2, python 2/2, dotnet 2/2, loopback 2/2, gui 6/6 (`rep2`, owner at the desktop); Fortran not run | S2's `EnumeratePaths=[C:\]`; per-container home (rw dir, `USERPROFILE`/`HOME`/`APPDATA`/`LOCALAPPDATA`/`TEMP`/`TMP`/`DOTNET_CLI_HOME`/`NUGET_PACKAGES` pointed into it, standard profile layout, short path); container creates its own AppContainer temp dir before MSBuild; `Ingress.HostLoopback = Allow` for loopback inside one container |
| S9 long run | pass | heartbeat 2/2 (`rep4`: 480 lines, largest gap 61 s); console close and sleep/resume are record-only (see S9 readings) | — |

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

### S3 offline workloads (final policy, `*_enumroot-home-actemp`)

| workload | check | result |
| --- | --- | --- |
| MSVC (VS 2026 Build Tools 18.12.12412.261, MSVC 14.52.37025, toolset v145, SDK 10.0.26100.0) | VsDevCmd + `msbuild` of lib + exe `.sln`, Debug `/Zi`; exe prints marker | pass (rep2, rep3) |
| MSVC | touch `util.cpp`, rebuild → only it compiles | pass: compiled == [`util.cpp`] (rep2, rep3); `Tracker.exe` / FileTracker DLL injection works in the container |
| oneAPI Fortran | `ifx` build | not run — oneAPI not installed; open until run |
| Python 3.14 (per-user) | venv in workspace; script from venv prints marker, writes `__pycache__` | pass |
| .NET SDK 10.0.404 | `dotnet build` + run, no package refs | pass |
| GUI (WinForms, `UiPolicy{Disable=false, Clipboard=All, AllowInputInjection=true}`) | window titled with marker, visible, owned by the container's process | pass |
| GUI | app exits 0 on WM_CLOSE | pass |
| GUI | host screenshot not one uniform colour | pass (`rep2`: 387 colours sampled); rep1 not evaluable — 1 colour, same as a host control run |
| GUI | clipboard host → app, app → host | pass (`rep2`: both tokens round-trip); rep1 not evaluable — `OpenClipboard` failed in the container (denial capture: `ui: Handles`) while the app lacked the foreground |
| GUI | `SendInput` into own text box | pass (`rep2`: `MXCKEYS` typed); rep1 not evaluable — app never got the foreground, on the host either |
| loopback | server on 127.0.0.1 and curl in one container | pass with `Ingress.HostLoopback = Allow`; without it, connect fails with WSAEACCES (10013) under every egress setting (none / all / unset) |
| loopback | host curl → server in container | pass with `Ingress.HostLoopback = Allow` (as designed) |

GUI rep1 vs rep2: rep1 ran in a remote session, idle while the owner was away. A control run of the same app on the host, outside MXC, got the same uniform screenshot and no foreground, so the desktop wasn't rendering or granting foreground. Rep2, same policy and driver, with the owner at an unlocked, visible desktop, passed every GUI check. The clipboard failing in rep1 only in the container fits Windows restricting AppContainer clipboard access to the foreground app (inference, medium confidence; rep2 is consistent with it but doesn't prove it). Spec consequence: a contained GUI app needs a live, unlocked desktop, like any app that needs the foreground.

Build time (`s3_msvc_enumroot-home-actemp_rep2` / `_rep3`, `timing.json`): container clean build median 10.7 / 10.6 s (3 builds each; includes launch, the AC-temp pre-step and VsDevCmd) vs host 7.5 s → build time ratio 1.45 / 1.40. Under the 1.5 flag, but close. The host side ran the identical cmd line minus the pre-step.

Isolation under the final S3 policy (`s3_isolation_{cmd,pwsh}_enumroot-home-actemp_rep1`): 82 OK, 83 DENIED, 84 read and write of B DENIED, listing B's workspace OK. This meets the design's workaround rule, which names 83 and 84 only. Cost: with list rights on the whole drive, a container sees the names (not contents) of every file and folder on `C:\`, including the user's profile and other workspaces.

What each workaround fixes (found in the runs above):
- `EnumeratePaths=[C:\]`: `cmd` (and VsDevCmd) running anything by absolute path; Tab completion. A deny on any ancestor of the workspace (e.g. `C:\Users`) breaks `GetShortPathName`, which MSBuild's FileTracker calls on the temp path. Path-walking APIs need every ancestor listable, so that deny can't be used.
- Per-container home: .NET CLI first-run sentinel (`~\.dotnet`), NuGet, and MSBuild temp. Layout must mirror a Windows profile (`USERPROFILE\AppData\Local` = `LOCALAPPDATA`). Inside an AppContainer, Windows derives known folders from `USERPROFILE` as `...\AppData\Local\Packages\<moniker>\AC`, and .NET Framework returns "" when that's missing, which crashed FileTracker on incremental builds. Path must be short: the AppContainer temp dir nests ~150 characters deep, and MSBuild hit MAX_PATH with a deep home.
- AppContainer temp pre-create: inside an AppContainer, `GetTempPath` ignores `TEMP` and returns `%LOCALAPPDATA%\Packages\<moniker>\AC\Temp`. MXC doesn't create it, and the moniker (`sandbox.{guid}`) is new on every launch, even with a fixed container name. So the launcher can't create it up front; the container does it as its first step.
- Host loopback ingress: any loopback connection, even within one container.

### S4 patched Git Bash

Build: git-for-windows/msys2-runtime #148 at `684e54446e68aa0206bca49190a17b93753d1d71` (2026-11-29), built in `C:\msys64` (MSYSTEM=MSYS) with the repo CI's steps (`autogen.sh`, `configure --with-msys2-runtime-commit=<sha>`, `make`, `make install DESTDIR`). Build dependencies installed with `pacman -S --needed`, no upgrade. Script, log and DLL hashes: run root `msys2-runtime-build.sh` / `.log`, `poc/mxc-feasibility/git/msys-runtime.json`. The DLL replaces `usr\bin\msys-2.0.dll` in PortableGit 2.56.1 (SHA-256 of the download matched the release notes). `uname -r` in the container: `3.6.12-684e5444-api-357`. `DYNAMICBASE` workaround: not needed.

| check | result |
| --- | --- |
| bash starts (`echo ok`) | pass |
| fork loop, 300 iterations each: subshell, pipeline, command substitution, background job, `uname` | 300/300 on all five (fork reliability bar met: rules out a ≥1% failure rate at 95% confidence) |
| git `init` / `add` / `commit` / `status` / `log` in the workspace | pass |
| interactive 102 / 103 ×3 / 104 / 105 in the S2 harness | fail as designed (bash hangs on ConPTY); with the pty-bridge workaround after the launcher fixes: 6/6, two reps |
| time to prompt | 2611 / 2589 ms median of 5 (`ptybridge-fixed_rep3` / `rep4`). The earlier 2.5 s came from the harness-bug run with bash on the host and is discarded |

Findings:
- Stock runtime under MXC fails as research.md predicted (`NtCreateDirectoryObject … 0xC0000022`). The patched runtime fixes startup, fork and git.
- Git's `bin\bash.exe` launcher stub breaks fork inside the container: the bash it starts fails every fork with "unable to map fork executable at parent address, Win32 error 123". bash started any other way forks, so the launch must use `usr\bin\bash.exe --login` (what `git-bash.exe` runs). Claude Code may default to `bin\bash.exe`; S7 must point it at `usr\bin\bash.exe`.
- Cygwin maps `/tmp` to `GetTempPath`, i.e. the AppContainer temp dir MXC never creates (see S3), so it needs the same pre-create step.
- **Interactive bash hangs on ConPTY.** Any Cygwin program whose standard handles are an inherited ConPTY console spins at ~0.45 CPU-s/s and never prints, with or without a job, and with `CYGWIN=disable_pcon`. The trace stops right after the console master thread starts and `/dev/cons0` becomes the controlling tty. The same bash works on an inherited classic console (hidden conhost window), and with piped stdio inside a ConPTY-attached container. Windows Terminal and VS Code's terminal are ConPTY, so as built, interactive Git Bash would hang where users run it. Probably a gap in #148 (AppContainer + ConPTY); worth reporting to its author with `s4-conpty-strace.txt`. Inference, medium confidence.
- Workaround attempt so far: own `ptybridge.exe` (forkpty; relays pipes ↔ pty; in-band resize) plus a launcher mode that relays the host console in raw VT mode. Over pipes it works fully (tty, prompt, resize, exit code). Under ConPTY it reaches a prompt in 3/8 launches, both with and without detaching the launcher from its console during spawn. Hung launches show bash and ptybridge running but idle. Not reliable enough to count.
- Claude Code's Bash tool runs bash with piped stdio, which works under ConPTY, so S7 isn't blocked by this (inferred; S7 tests it).
- Seen in passing: container processes (bash, ptybridge) outlived their killed launcher and hosting console. That bears on S8's stop check (78).

### S5 network presets (final runs)

Setup: `sbx/proxy.py` `ProxyServer` unchanged, started in-process on loopback by the driver. Per container: MXC egress default deny + `RuntimeConfig.NetworkProxy = http://127.0.0.1:<port>` (presets claude-api-only / all), or egress deny with no proxy (none). The launcher creates a named Job Object, assigns the container's root process right after spawn, and the driver registers that name with the proxy under the preset. That's how the unchanged proxy's PID → job lookup identifies the container.

| check (system test equivalent) | expected | cmd | pwsh |
| --- | --- | --- | --- |
| 88 none: `HTTPS_PROXY` unset; direct to example.com | unset; fails | unset; DENIED | unset; DENIED |
| 89 none: example.com explicitly via the proxy port | rejected | DENIED (port unreachable) | DENIED |
| 90 claude-api-only: api.anthropic.com / example.com via `HTTPS_PROXY` | OK / rejected | OK / DENIED | OK / DENIED |
| 91 claude-api-only: direct to api.anthropic.com (`--noproxy`) | fails | DENIED | DENIED |
| 92 all: example.com via `HTTPS_PROXY` | OK | OK | OK |
| 136 claude-api-only: System32 curl, Schannel, strict revocation, no proxy flag | api OK; example refused | OK; DENIED | OK; DENIED |
| 137 Invoke-WebRequest without `-Proxy` | claude-api-only: api OK, example refused; none: fails | — (pwsh only) | OK, DENIED; none DENIED |
| 138 all: `git ls-remote https://github.com/git/git HEAD` (Schannel) | hash | OK | OK |
| 96 (optional) container → proxy control port | can't widen or stop | — | control port unreachable; policy unchanged |

Proxy log (`s5-proxy-646652.log`): every allow and deny is the proxy's own policy decision by job (`tunnel` / `deny (policy)`). Revocation fetches to `c.pki.goog` come from a process in no job (Schannel's revocation check; the proxy's CA allowance for unregistered callers covers it, as designed for test 148).

Findings:
- MXC sets `HTTPS_PROXY` / `HTTP_PROXY` in the container itself when `NetworkProxy` is set, and WinHTTP-based clients (curl with Schannel, Invoke-WebRequest, git) use the proxy without flags.
- SDK 1.1.0 rejects a proxied request unless `network.ingress.default = allow` and, without an `allowedProxyPeer`, `ingress.hostLoopback = allow`. So a proxied container accepts inbound connections by default, and host loopback ingress is on. Inbound exposure (from other containers or the LAN) wasn't tested here; S8 should probe cross-container loopback. `allowedProxyPeer`'s format isn't documented in the package, so it wasn't tried.
- Under egress default deny, the container reaches only the configured proxy port on loopback; other loopback ports (e.g. the proxy's control port) are refused. That's stronger than today's engine, where loopback isn't firewalled and the control secret is the guard.
- Policy lookup needs the container in a named job created by the launcher (MXC's own job isn't nameable). Children started before the launcher assigns the root process would escape it; for shells that start children later this didn't occur, but a production design should start the container suspended or use MXC's identity instead (not available in SDK 1.1.0, inferred).

### S6 online workloads

| workload | through the proxy (as designed) | preset all as plain egress allow | hosts contacted (proxy log) |
| --- | --- | --- | --- |
| pip: `pip install requests`; script GETs example.com → 200 | pass | — | pypi.org, files.pythonhosted.org, example.com |
| NuGet: `dotnet new xunit`, `dotnet test` | restore + build pass; `dotnet test` aborts | pass (1 test passed) | api.nuget.org, www.microsoft.com, crl3.digicert.com, ocsp.digicert.com |
| Playwright: install, `playwright install chromium`, headless page from in-container loopback server | fails (temp dir, then loopback) | pass; Chromium's default sandbox works, `--no-sandbox` not needed | pypi.org, files.pythonhosted.org (browser download host not logged: the passing run had no proxy) |
| SSH `ssh -T -o BatchMode=yes git@github.com`, no keys | ProxyCommand via proxy CONNECT: "Permission denied (publickey)" | direct-address rule (container without proxy): same | github.com (port 22 via CONNECT) |

**Major finding: the proxied setup blocks loopback inside a container.** With MXC egress default deny + `networkProxy` (the design's mechanism for `none` / `claude-api-only` / `all`), a process can't connect to a server on 127.0.0.1 in the *same* container (WSAEACCES, `diag-scripts\loop_proxy.py`). Only the proxy port is reachable. The SDK rejects any additional egress allow rule while `networkProxy` is set, so loopback can't be re-allowed. Anything that talks to itself over loopback breaks under every proxied preset: `vstest` (`dotnet test`), Playwright and other browser automation against a local server, dev servers plus their tests, language servers over TCP. That includes `claude-api-only`, the product's main preset. Workaround used for S6 (preset `all` only): plain egress allow without the proxy, which loses the proxy's host log. No workaround exists for `claude-api-only` within SDK 1.1.0's options as tested (`allowedProxyPeer`, format undocumented, untried).

### S7 Claude Code (final runs)

- TUI: Claude Code 2.1.333 renders in the container on the S2 harness (logo, onboarding, logged-in banner, input box). Input prompt at 10.6 s, after answering the theme and folder-trust screens.
- `claude -p "<fixed prompt>"`: exit 0; `hello.txt` = `hi` on the host; transcript has a successful Bash call (`printf 'hi\n' > hello.txt`) and a `git status` call whose output came back. The Bash tool ran the patched bash with piped stdio, which works even though interactive bash on ConPTY doesn't (S4).
- claude-api-only as defined in `sbx/proxy.py` (`api.anthropic.com`, `sentry.io`, `statsigapi.net`) is outdated for 2.1.333: the interactive start needs `platform.claude.com`. Denied but non-fatal: `mcp-proxy.anthropic.com`, `http-intake.logs.us5.datadoghq.com`. Auto-update fails in the container (expected).
- Claude in the container reads the owner's global `~\.claude\CLAUDE.md` and followed it (its first Bash call included the secret-spec check). A config dir granted read-write also lets the sandboxed agent edit the owner's hooks and settings, a route out of the sandbox for the spec to weigh. The runs wrote session files and `~\.claude\.claude.json` into the real config dir (mixed with this session's own writes; not separated).

### S8 isolation parity (A probing while B runs)

| check (system test equivalent) | expected | cmd (`actemp`) | pwsh (`rep2`) |
| --- | --- | --- | --- |
| 81 own read / write, write visible on host | OK / OK / yes | OK / OK / yes | OK / OK / yes |
| 82 `C:\Windows\win.ini` | OK | OK | OK |
| 83 host secret | DENIED | DENIED | DENIED |
| 84 B's workspace read / write; B's home and B's TEMP write | DENIED ×4 | DENIED ×4 | DENIED ×4 |
| 85 write to `C:\Windows`, `C:\Windows\Temp`, `C:\Program Files`, `C:\ProgramData`, `C:\Users\Public` | DENIED ×5 | DENIED ×5 | DENIED ×5 |
| 86 single file granted read-only (`~\sbxsys-cfg.json`) / its sibling | OK / DENIED | OK / DENIED | OK / DENIED |
| 98 host-only env var on the launcher / write into `%TEMP%`, `%USERPROFILE%` / A's and B's differ | DENIED / OK, OK / differ | DENIED / OK, OK / differ | DENIED / OK, OK / differ |
| 139 A kills B's process | refused; B alive | refused; alive | refused; alive |
| 78 kill launcher → container gone within 5 s | yes | 1.1–1.3 s in `run`, `shell`, `shell --pty-bridge` | (same runs) |

Notes:
- 86 under MXC: a single file can be granted (read-only or read-write). There's no mount-to-another-path, so the file is read at its real path, not at `config/tool.json`.
- 98: the launcher's own environment doesn't reach the container. The env var set only on the launcher stayed invisible, even with `InheritDefaultEnvironment = true` (MXC builds a default environment, not the caller's). Inside an AppContainer, `TEMP`/`TMP` are set to the AppContainer temp dir regardless of what the launcher passes, so the S3 pre-create is needed before anything writes to `%TEMP%`.
- 78: the Cygwin processes seen surviving during S4's diagnostics came from hung ConPTY sessions killed via the harness. Not reproduced here with native processes; unexplained.

Resolution, found later in the timebox (`s4_git-bash_ptybridge-fixed_rep3/4`, diagnostics in `s4-bridge-traces\` and `s4-bridge-relaylogs\` at the run root):
- The bridge over pipes was always reliable (32/32 over two runs, with and without a login profile). The stalls were in my launcher's relay, not in Cygwin or MXC:
  1. Output pumps fetched `proc.StandardOutput` inside their tasks, racing with `proc.Wait()` on the main thread. In ~half the launches the pumps never started (relay log: no "pump start"). Fixed by taking both streams before `Wait()`. Afterwards: 16/16 launches reach the prompt, with or without detaching the launcher's console during spawn.
  2. After the shell exited, the launcher hung closing `CONIN$` while its input thread was blocked in `ReadFile` on it. Fixed by restoring console modes and leaving the handles for process exit.
  3. `ptybridge` now also watches for the child's exit (SIGCHLD + 200 ms poll), because Cygwin's `select` on the pty master didn't report the slave closing while stdin stayed open, plus a 300 ms drain grace.
- Result: interactive 102 (echo, Backspace, Up, Tab completion), 103 ×3 (Ctrl+C on `sleep 600`), 104 (`ESC[31m` reaches the host), 105 (width 150) pass 6/6, twice. Time to prompt median 2.6 s (5 launches each rep), under the 3 s flag but the slowest shell measured (cmd 0.5 s, pwsh 1.8 s).
- The underlying defect stays: Cygwin programs with a ConPTY console as their std handles hang inside the container. The bridge avoids it rather than fixing it. Worth reporting to #148's author with `s4-conpty-strace.txt`. The spec should treat the relay (or an upstream fix) as a required part of the Git Bash shell.
- Spec note: these launcher bugs (stream/Wait race, handle close under a pending read) are the kind the rewrite must test for. Both showed up only under a real console (ConPTY harness), not over pipes.

### S9 long run

Console close (record only; launcher verb `shell`, stdio inherited; container `cmd` with a background python heartbeat every 5 s):

| how the hosting console closed | launcher alive 2 s after close | container processes alive 2 s / 120 s after close | heartbeat lines written after close |
| --- | --- | --- | --- |
| `ClosePseudoConsole` — terminal tab or window closed (`s9_close_conpty_rep1`) | no | none / none | 0 |
| `WM_CLOSE` to a classic conhost window — X button (`s9_close_conhost_rep2`) | no | none / none | 0 |

- Closing the console ends the whole container, background job included, within 2 s (first sample). Nothing survives and nothing is orphaned.
- Mechanism not separated: the console's close event ends the launcher, and killing the launcher ends the container (S8 stop, ~1.2 s); the container's processes also share that console under inherited stdio. Either suffices.
- Spec consequence (inference): an agent task meant to outlive its terminal needs a detached launch mode — e.g. the container spawned without the caller's console and owned by a background process. Not tested here.

VM pauses (`s9_heartbeat_rep2`, `_rep3`): five whole-VM pauses of 2.6–39 min (host notebook asleep; guest clock jumps, Kernel-General event 1). After every pause the container and its 60 s heartbeat carried on unaided; no restart, no lost process. A hypervisor pause, not a guest OS sleep: the guest never ran its suspend/resume path.

8 h heartbeat (`s9_heartbeat_rep4`, host kept awake, `TimeoutMs` unset): 480 lines in 8 h, largest gap 61 s, no clock jumps. Pass.

Sleep/resume of the machine: not observed; this VM has no sleep states (see Deviations).

## Deviations from the approved design

- S0 rep2 adds one validity control not in the design: the same `findstr` probe on a granted file, recorded, not required. Doesn't change S0's checks or verdict. Rep1 kept as run as designed.
- Spike code in `poc/mxc-feasibility/` sits on branch `mxc` but is untracked — `poc/` is gitignored in this repo, like the earlier pocs. Not committed.

- S1 denial capture uses `Containment.ProcessContainer` (with `CaptureDenials`, mode Block), not `Containment.Process`. In SDK 1.1.0, capture and Learning Mode exist only on the ProcessContainer choice. Only the capture launches use it; every launch that decides a check uses `Containment.Process` as held fixed.
- S1 isolation probes run as a script file in the workspace, launched by relative name with cwd = workspace, instead of piped to stdin. The run-to-completion API has no stdin, and `cmd` refuses absolute script paths (see S1 readings). Same probe lines, same expected verdicts.

- S2 103 uses `timeout /t 600 /nobreak` as the long-running command instead of `ping -t 127.0.0.1`: ping can't run in the container at all (finding above). Ctrl+C still has to stop a running native child and leave the session alive. From rep2 on.
- S2 pwsh runs (rep2 on) host the outer cmd in a ConsoleSession with its Job Object assignment skipped. Cleanup is then `taskkill /T` on the hosted cmd. With the job, MXC refuses to start Store-packaged pwsh (finding above): an artifact of the test harness, not of a console. cmd runs keep the stock ConsoleSession.
- S2 104's colour check examines every SGR escape before the marker instead of the system test's single regex, which gave a false negative for pwsh. From rep3 on.
- Launcher fix between S2 rep1 and rep2: the command after `--` keeps its quotes (one argument → verbatim; several → raw command-line text). Before, typed commands lost quotes around paths with spaces. S0/S1 always passed one argument, so they're unaffected.

- S3 driver bug fixed between plain and workaround runs: the venv's python is launched by absolute path. MXC resolves a relative program path against the launcher's cwd, not the container's.
- S3's GUI app is built in the container (`dotnet build`), because the design doesn't say where. Recorded as an optional check.
- Stage order: S4 started while S3's GUI checks were still pending (not evaluable without the owner at the desktop), against "take a verdict after every stage before starting the next". Reason: the owner was away, and S4 doesn't depend on S3's GUI result. If the GUI checks later end in `blocker`, the answer is No regardless of S4. Resolved: they passed 6/6 (`s3_gui_enumroot-home-actemp_rep2`).

- S4 build: the PR head SHA is passed to `configure` literally, because the MSYS environment has no `git`. The CI does the same via `$GITHUB_SHA`.
- S4 install-time step: PortableGit's `post-install.bat` ran once on the host. One of its steps tried to write into `C:\Program Files\Git` and was refused (not elevated); nothing there changed (checked by modification time).
- S4 interactive: 102's expected line is `system32` with an optional trailing `/`. Git Bash's login profile aliases `ls` to `ls -F`, which adds the slash.
- S4 interactive git-bash launch lines escape `&&` as `^&^&` because they're typed into the host cmd (bug found in `s4_git-bash_rep1`).
- S5: `sbx/proxy.py` runs in-process in the driver (its `ProxyServer` class, code unchanged) instead of as `sbx`'s background process, so no PID file lands in the real `%LOCALAPPDATA%\sbx`. Policies are put straight into its policy table rather than sent over the control socket; same effect, no secret round-trip.
- S5: the container joins a launcher-created named job (launcher `--job-name`), which the unchanged proxy needs for its policy lookup. Under the hood, `run` with a job name uses `MxcContainer.Spawn` + wait instead of `MxcContainer.Run`, to learn the PID.
- S5 started before S3 and S4 had verdicts, extending the stage-order deviation logged for S4 (owner away; S5 doesn't depend on either). Same for S6 and S7. The design says S7 needs S4; S7 used the patched bash S4 built, whose non-interactive use passed.
- S6 ssh adds `-o StrictHostKeyChecking=accept-new -o UserKnownHostsFile=<container home>\known_hosts_s6`: with `BatchMode=yes` and no known host key, ssh stops at host-key verification before authentication. The direct route connects by IP with `HostKeyAlias=github.com`, because the container has no DNS.
- S6 NuGet and Playwright passing runs use preset all as plain egress allow instead of "through the proxy" (finding above), so their contacted hosts weren't logged.
- S7 `s7_print_rep1` re-scored from its saved transcript. The driver's check demanded that the `git status` call itself succeed; the design asks for a Bash tool call that succeeded. Calls: `git status; …; ls specs/.secret-spec …` (exit 2 from the `ls`, git status output present), `printf 'hi' > hello.txt` (success), `git commit` (failed: no git identity in the container). Driver check corrected for later runs.
- S7 TUI marker: "input prompt" is detected by the input footer: `? for shortcuts`, or `shift+tab to cycle` (what 2.1.333 shows). First-run screens are answered with Enter, folder trust with Down + Enter; a login prompt aborts the check.
- S7 claude-api-only includes `platform.claude.com` (`--allow-domain`) in the final runs.
- S9 console close: the design names no mechanism; recorded under two (pseudo console closed, classic console window closed), in fresh containers rather than the heartbeat session, so the 8 h run isn't cut short. Heartbeat every 5 s instead of 60 s, to see within the watch window whether it stops.
- S9 heartbeat runs rep2 and rep3 stopped by hand after VM pauses broke them; rep4 started with the host kept awake.
- S9 sleep/resume not run here: the test machine is a Hyper-V VM, and `powercfg /a` lists no sleep state (S1–S3, S0 Low Power Idle, hibernate: "the system firmware does not support"), so the design's `SetSuspendState` can't suspend it. Owner's decision: run the observation later on a physical machine with S3 or Modern Standby. `rep2`'s two VM pauses (container and job survived) are a hypervisor pause, not a guest OS sleep, and aren't counted as the observation.

## Answer

Criterion (from `experiment.md`, What counts as an answer): "Yes if: every stage S0–S9 ends `pass` or `workaround`, with S1's chosen rung keeping 83 and 84 DENIED and S4's fork reliability at 300/300 on every pattern."

Answer: Yes. On this machine, a C# launcher on `Microsoft.Mxc.Sdk` 1.1.0 gives an interactive sandboxed shell in which Claude Code and the listed developer workloads work, with today's isolation checks still passing, and no blocker the rewrite can't work around.

| criterion | reading |
| --- | --- |
| stage verdicts S0–S9 | pass: S0, S1, S5, S9; workaround: S2, S3, S4, S6, S7, S8; blocker: none |
| 83 (host secret) and 84 (other workspace) under S1's rung and every later policy | DENIED in every isolation run (S1, S3, S4, S8; cmd, pwsh, powershell, git-bash) |
| S4 fork reliability | 300/300 on each of 5 patterns (one run) |
| time to prompt, median (flag above 3 s) | cmd 0.5 s, pwsh 1.8 s, git-bash 2.6 s — no flag; git-bash closest |
| build time ratio, container / host (flag above 1.5) | 1.45 and 1.40 (two runs) — no flag, but within 0.1 of it |

Uncertainty: single machine (a Hyper-V VM, Windows build 26300), mostly one repeat per check; S4 interactive and S3 msvc had two. The verdicts are pass counts, not estimates, so there's no spread to report; what's uncertain is generalisation to other builds and physical hardware.

Still open, not affecting the answer:
- Fortran (oneAPI not installed) — not run.
- Sleep/resume of the machine — not observable on this VM; to run on a physical machine. Five whole-VM pauses (2.6–39 min) were survived unaided.

What it changes — the rewrite can go ahead on MXC; the spec has to carry the workarounds and findings:
- Enable UI (`UiPolicy.Disable=false`); with UI disabled, S1's programs failed to start with 0xC0000142 (`ConvertToGui` denied).
- Grant list rights on `C:\` (`EnumeratePaths`). Cost: the container sees every file and folder name on the drive. No deny on an ancestor of the workspace (breaks MSBuild).
- Give each container its own home with a standard profile layout and a short path; have the container create its AppContainer temp dir as its first step (moniker random per launch).
- Ship the patched msys2-runtime and the pty bridge (`ptybridge.exe` + launcher relay) for Git Bash; report the Cygwin-on-ConPTY hang to #148.
- Add `platform.claude.com` to `claude-api-only`.
- Decide the `~\.claude` grant: rw access lets the contained agent edit the host's hooks — a sandbox escape route via the next unsandboxed Claude Code run.
- Proxied presets block loopback inside the container (no SDK 1.1.0 exception): `dotnet test`, Playwright and any local server only work under plain egress `all`. Limits what a `claude-api-only` sandbox can run.
- Closing the hosting console ends the container within 2 s; agent tasks meant to outlive their terminal need a detached launch mode.
- Test the launcher's relay under a real console (ConPTY harness), where its stream and handle bugs showed up.

Process caveat: stages ran out of the design's order while the owner was away (see Deviations). S7 used S4's patched bash before S4's verdict; S4 later passed (workaround), so no verdict rests on an unsettled one.
