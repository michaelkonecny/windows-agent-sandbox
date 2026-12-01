# MXC feasibility — Experiment

Status: draft
Last updated: 2026-12-01

## Question

On this machine, can a C# launcher built on `Microsoft.Mxc.Sdk` 1.1.0 (ProcessContainer backend) give an interactive sandboxed shell in which Claude Code and the developer workloads listed under Checks per stage work, while the isolation checks of today's system suite (`specs/tests.md`, system) still pass — with no blocker the rewrite can't work around?

Falsified by: any stage below ending in `blocker` (see What counts as an answer).

## Stages

Explore incrementally. Order stages by risk to the whole rework divided by cost, so the cheapest check that could kill the plan runs first. Take a verdict after every stage before starting the next.

| stage | what it settles | why at this position | estimate (agent hours) |
|---|---|---|---|
| S0 baseline | re-run the 2026-12-01 probe under these rules | cheap; confirms the platform | 0.25 |
| S1 native launch | which policy lets ordinary programs start — system tools, tools in Program Files, tools installed per user under `C:\Users\michael` — and the root cause of `0xC0000142` | if programs need read access that exposes the host secret, read confinement — MXC's main gain — is lost | 1.5 |
| S2 console handoff | `SpawnStdio.Inherit` gives a usable terminal: typing, line editing, Ctrl+C, colour, resize, exit code | Claude Code is a TUI; a broken console kills the interactive product | 2 |
| S3 offline workloads | MSVC C++ build, oneAPI Fortran build, Python app, .NET build, GUI app with clipboard and input injection, loopback server reachable inside and from the host — no network needed | high, cheap-to-find risks: DLL injection by MSBuild's `Tracker.exe`, compiler server processes over named pipes, window access | 3 |
| S4 patched Git Bash | our build of git-for-windows/msys2-runtime#148 runs bash, fork, pipelines, git under MXC | default shell and Claude Code's Bash tool; most expensive stage, so after the cheaper killers | 4 |
| S5 network presets | per-container egress deny plus our allowlist proxy reproduce `none` / `claude-api-only` / `all` | core feature; MXC proxy plumbing unproven end to end | 2 |
| S6 online workloads | `pip install`, NuGet restore + `dotnet test`, Playwright with Chromium, SSH handshake to GitHub | needs S5; adds package managers, a nested browser sandbox, non-HTTP egress | 3 |
| S7 Claude Code | Claude Code runs in the container, renders its TUI, completes a task using its Bash tool | product goal; needs S2, S4, S5 | 2 |
| S8 isolation parity | two containers can't see or kill each other, env not leaked, stop kills the tree | lower risk; MXC is designed for this | 2 |
| S9 long run | a container with no timeout keeps running for hours; behaviour when its console closes and across sleep | needed for hours-to-days agent tasks; last because it takes 8 h of wall time, little agent time | 1 (+ 8 h wall) |

Stage verdicts, recorded per stage:
- `pass` — every required check of the stage gives its expected result.
- `workaround` — passes only with a deviation from the plain setup, and the deviation meets every rule under Acceptable workarounds. Record the deviation.
- `blocker` — a required check fails, and no acceptable workaround is found within the stage's timebox (2× its estimate).

Continue/stop after each stage:
- `pass` or `workaround` → start the next stage.
- `blocker` in any stage except S4 → stop. Write results; the answer is No.
- `blocker` in S4 → continue with `pwsh` as the sandbox shell in S6–S9; Git Bash is required, so the best reachable answer becomes No for now (see What counts as an answer).

Acceptable workarounds:
- Keep elevation out of every launch; install-time elevation is fine.
- Make no machine-wide change that weakens security for other processes — e.g. no ACL edits on global object directories, no system-wide ASLR exemption.
- Keep checks 83 (host secret) and 84 (other workspace) at DENIED under the policy actually used.
- Ship third-party or patched components only inside our own install directory — never patch `C:\Program Files\Git`.
- Grant per-user tools read-only by their exact install dir (e.g. `C:\Users\michael\AppData\Local\Programs\Python`), never the whole profile.

## Checks per stage

Check numbers refer to `specs/tests.md`, system. "Equivalent" means: same probe, same expected verdict, launched through the spike launcher instead of `sbx start`. Required unless marked optional.

S0 baseline:
- Platform support reports ProcessContainer, tier BaseContainer, no warnings.
- `cmd /c echo` runs; write+read in the granted folder works and appears on the host; reading `C:\Users\michael\code\sandbox\pyproject.toml` → DENIED; `curl https://example.com` with no network policy → fails.
- Record (no expectation): exit status of `whoami`, `git.exe --version`, stock Git Bash.

S1 native launch — programs: `whoami /user`, `git.exe --version`, `pwsh -c 1`, `powershell -c 1`, `curl.exe --version`, per-user `python.exe -c 1`, per-user `claude.exe --version`. Run them under each policy rung, lowest first; stop climbing at the first rung where all start:
- R1: workspace read-write only.
- R2: R1 + read-only `C:\Windows`.
- R3: R2 + read-only each tool's install dir (Program Files dirs, and the exact per-user dirs: `...\AppData\Local\Programs\Python\Python314`, `~\.local\bin`).
- R4: R3 + UI policy variants (the SDK's `UiPolicy`), one at a time.
- R5: read-only `C:\` + denied `C:\Users`, except the workspace and the R3 per-user dirs.
- At each failing rung, capture denials (`captureDenials` / Learning Mode) and record what was denied.
- Required: all programs start at some rung, and checks 82, 83, 84 (equivalents) hold at that rung.
- Verdict: R1–R4 → `pass`; R5 → `workaround`. For R5, record what each program was denied at R4, so the spec can replace the broad grant with exact per-tool folders.

S2 console handoff — `cmd` and `pwsh`, launched with `SpawnStdio.Inherit` inside a `console.py` ConsoleSession:
- Equivalents of 100 (prompt appears, command output, exit code returns to host), 102 (line editing), 103 (Ctrl+C stops command, session survives), 104 (colour escape reaches host intact), 105 (resize reported), 106 (host console modes restored).

S3 offline workloads — S1's rung plus read-only on each toolchain's install dir; sample projects in `poc/mxc-feasibility/samples/`, copied into the workspace per run:
- MSVC C++: from a VS developer environment (`VsDevCmd.bat`) inside the container, `msbuild` a two-project `.sln` (static lib + exe, Debug, `/Zi`) → exe runs and prints its marker; touch one `.cpp` and build again → only that file recompiles (MSBuild log shows one `cl` compile), exit 0.
- oneAPI Fortran: after `setvars.bat`, `ifx` builds and runs a one-file program → prints its marker. Required only if oneAPI is installed when S3 starts; otherwise record `not run` and run it once oneAPI is installed.
- Python: per-user Python creates a venv in the workspace; a stdlib-only script run from the venv prints its marker and writes `__pycache__`.
- .NET: `dotnet build` and run of a console project with no package references → prints its marker.
- GUI — UI policy: UI enabled (`ui.disable: false`), clipboard `all`, input injection allowed:
  - A WinForms or WPF test app opens a window titled with a marker. Host side finds a visible top-level window with that title owned by the container's process; a host screenshot of it is not one uniform colour; the app exits 0 when told to close.
  - Clipboard: the host puts a token on the clipboard, the app reads it; the app puts a second token on the clipboard, the host reads it.
  - Input injection: the app sends keystrokes to its own text box with `SendInput`; the text box then holds them.
- Loopback, inside: `python -m http.server` on `127.0.0.1` inside the container; `curl` inside the same container fetches a file from it.
- Loopback, from the host: with host loopback ingress allowed, `curl` on the host fetches a file from the server inside the container.
- Record: MSVC build wall time in the container vs the same build on the host (time to build).

S4 patched Git Bash — portable Git for Windows 2.56.1 with `msys-2.0.dll` built from #148 at a recorded head SHA, inside the spike directory:
- Bash starts (`echo ok`).
- Fork loop: subshell `(echo x)`, pipeline `echo a | tr a b`, command substitution `$(echo x)`, background job `sleep 0.1 & wait`, `uname` — 300 iterations each.
- Git workflow in the workspace: `git init`, `add`, `commit`, `status`, `log`.
- Interactive: equivalents of 102, 103, 104, 105 for git-bash in the S2 harness.
- If fork fails with "Loaded to different address": set `DYNAMICBASE` on every MSYS DLL in our copy and repeat once (allowed workaround, recorded).

S5 network presets — host-side allowlist proxy (existing `sbx/proxy.py`, unchanged), MXC egress default deny plus the proxy in `NetworkPolicy.RuntimeConfig`:
- Equivalents of 88, 89, 90, 91, 92, 136, 137, 138.
- Optional: 96 (sandbox can't drive the proxy's control port).

S6 online workloads — preset `all` through the proxy, so failures point at the workload, not the allowlist. Record every host each workload contacted (from the proxy log) for the future presets:
- pip: `pip install requests` into the S3 venv; a script imports it and fetches `https://example.com` → HTTP 200.
- NuGet: `dotnet new xunit`, `dotnet test` against nuget.org → tests pass.
- Playwright: `pip install playwright`, `playwright install chromium`, a headless script loads a page from an in-container loopback server and reads its title → marker title. Chromium runs its own sandbox; record whether it needed `--no-sandbox` (allowed workaround only if the default fails).
- SSH egress, no credentials: `ssh -T -o BatchMode=yes git@github.com` (Windows OpenSSH) → output contains "Permission denied (publickey)", proving the SSH handshake reached GitHub. Network route for port 22: a direct-address egress rule for GitHub's SSH endpoint, or `ProxyCommand` through the proxy's CONNECT — record which worked.

S7 Claude Code — `claude.exe` (the version installed on the host), `claude-api-only` preset, Claude config dir granted read-write, git-bash from S4 (or `pwsh` if S4 blocked):
- TUI renders in the S2 harness: its input prompt appears within 30 s.
- `claude -p` with a fixed prompt: "Run `git status` in this repo using your Bash tool, then create `hello.txt` containing `hi`." → exit 0, `hello.txt` contains `hi` on the host, transcript shows a Bash tool call that succeeded.

S8 isolation parity — two containers A and B, each with its own workspace:
- Equivalents of 81, 82, 83, 84, 85, 86, 98, 139 (cross-container kill refused).
- Stop: killing the launcher's process (or `MxcProcess.Kill`) → every process of the container gone within 5 s (equivalent of 78).

S9 long run — `TimeoutMs` left unset (no timeout), `cmd` shell via the S2 harness:
- A background job in the container appends a timestamp to `heartbeat.log` in the workspace every 60 s; after 8 h the log has ≥ 475 lines and no gap over 180 s.
- Record (no expectation): what happens to the container and the job when the hosting console closes; whether the job survives sleep and resume of the machine (one cycle, ≥ 5 min asleep).

## Metrics

### stage verdict
- Answers: whether the stage hit a blocker — the falsifying observation for the Question.
- Quantity: `pass` / `workaround` / `blocker`, per stage, plus the recorded deviation for `workaround`.
- Aggregation: none; one verdict per stage, derived from check pass count and the workaround rules.
- Read from: `results.md`, stage section.
- Provenance: new for this experiment.

### check pass count
- Answers: how much of each stage's required behaviour works; feeds stage verdict.
- Quantity: required checks giving their expected result / required checks in the stage.
- Aggregation: per stage, per shell where checks are per shell.
- Read from: `PROBE <id> OK|DENIED` lines (via `tests/system/probes.py` `parse`) for isolation checks; ConsoleSession `expect` outcomes for console checks; exit codes, markers and host-side file content for the rest. Saved in each run dir as `checks.json`.
- Provenance: reuses the probe-line convention from `tests/system/probes.py`, the ConPTY harness from `tests/system/console.py`, and the check catalogue from `specs/tests.md` (system).

### minimal policy rung
- Answers: S1 — how much read access programs need, i.e. what read confinement costs.
- Quantity: lowest rung R1–R5 at which all S1 programs start; denied paths captured at each failing rung.
- Aggregation: none.
- Read from: S1 run dirs, `launch.json` (exit status per program per rung) and `denials.json`.
- Provenance: new.

### fork reliability
- Answers: S4 — whether patched bash forks reliably, not just once (MSYS2-packages#6789 saw 2/50 under forced ASLR).
- Quantity: successful iterations / 300, per fork pattern.
- Aggregation: per pattern; S4 requires 300/300 on every pattern — catches a 1% failure rate with 95% confidence (0.99^300 ≈ 0.049).
- Read from: S4 run dir, `fork.log` (one line per iteration: pattern, index, ok/fail, stderr excerpt).
- Provenance: new; iteration count mirrors MSYS2-packages#6789.

### time to prompt
- Answers: whether launch latency makes the interactive product unusable — informative, not a pass/fail gate.
- Quantity: milliseconds from launcher start to the shell prompt on screen.
- Aggregation: median of 5 launches, per shell.
- Read from: S2 / S4 run dirs, `timing.json`.
- Provenance: new.

### build time ratio
- Answers: S3 — whether sandboxed builds are slow enough to matter — informative, not a pass/fail gate.
- Quantity: container wall time / host wall time for the clean MSVC sample build.
- Aggregation: median of 3 builds each side.
- Read from: S3 run dir, `timing.json`.
- Provenance: new.

## Variants

Not an A/B comparison. Within a stage, runs vary only:
- shell: `cmd`, `pwsh`, `powershell`, patched `git-bash`;
- policy rung (S1 only);
- network preset (S5 only);
- SSH network route (S6 only).

Repeats:
- Deterministic checks: 1 run each.
- Fork loop: 300 iterations per pattern — catches intermittent fork failures down to ~1%.
- Time to prompt: 5 launches; build time: 3 builds per side — enough for a median, no statistical claim.
- Ctrl+C (103 equivalents): 3 repeats — timing-sensitive.

## Held fixed

- Machine: Windows 11 26H2 build 26300.9974, x64, unelevated host user.
- MXC: `Microsoft.Mxc.Sdk` 1.1.0 from NuGet, its bundled `mxc_ffi.dll`; containment `Process`; assert tier BaseContainer via `MxcContainer.Probe` before every launch and record it.
- .NET SDK 10.0.404; spike launcher targets `net10.0`.
- MSVC: Visual Studio 2026 Build Tools (C++ workload), version recorded at S3 start. Full Visual Studio and oneAPI may be installed later by the owner; record versions when present.
- Git for Windows 2.56.1 (stock install for S0/S1; portable copy for S4).
- msys2-runtime: git-for-windows/msys2-runtime#148 at the head SHA recorded when S4 starts; built in MSYS2 at `C:\msys64`.
- Python 3.14.10, per-user install.
- Claude Code: version installed at S7 start, recorded (2.1.333 on 2026-12-01).
- Proxy: `sbx/proxy.py` at the `mxc` branch commit recorded at S5 start.
- SSH: Windows OpenSSH client, no keys.
- Credentials: none granted, except Claude Code's own config dir in S7 (it can't run logged out).
- Fixtures: `sbxsys-a`, `sbxsys-b` workspaces with `secret.txt` tokens and `~\sbxsys-host-secret.txt`, same as the system suite.
- MXC telemetry: left at SDK defaults; not varied.

## Procedure

Spike code lives in `poc/mxc-feasibility/` on branch `mxc` (throwaway, not production).

Prerequisites, done before S0:
- Visual Studio 2026 Build Tools with the C++ workload installed.

Steps:
1. Build the launcher: `dotnet new console` in `poc/mxc-feasibility/launcher`, add `Microsoft.Mxc.Sdk` 1.1.0. Subcommands:
   - `probe` → platform support, backends, and `MxcContainer.Probe` of the request, as JSON.
   - `run --rw <dir>... --ro <dir>... --deny <dir>... [--ui <variant>] [--net none|proxy:<port>|all] [--egress-allow <ip:port>...] [--capture-denials] -- <command line>` → `MxcContainer.Run`, writes `launch.json` (exit code, stdout, stderr, warnings, tier).
   - `shell` with the same policy flags → `MxcContainer.SpawnWithExtendedOptions` with `SpawnStdio.Inherit`; exits with the workload's exit code.
2. Write sample projects in `poc/mxc-feasibility/samples/`: MSVC `.sln` (lib + exe), Fortran one-file program, Python script, .NET console app, WinForms/WPF window app (clipboard read/write, `SendInput` to its own text box), Playwright script plus a static page.
3. Write Python drivers in `poc/mxc-feasibility/drivers/`, importing `tests/system/probes.py` and `tests/system/console.py` (read-only reuse, no edits). One driver per stage: `s0.py` … `s9.py`. Each writes `checks.json` and its stage-specific logs into its run dir.
4. Run each stage in order: `python poc/mxc-feasibility/drivers/s<k>.py --out <run dir>`, then take its verdict and apply the continue/stop rule. Stage-specific setup:
   - S1: driver climbs R1→R5, with `--capture-denials` on failing rungs.
   - S2: driver hosts cmd in a ConsoleSession and types the `launcher shell` command for `cmd` and `pwsh`.
   - S3: driver copies each sample into the workspace, builds and runs it in the container; repeats the MSVC clean build 3× in the container and 3× on the host.
   - S4: clone git-for-windows/msys2-runtime, check out PR #148's head, record the SHA; build `msys-2.0.dll` in MSYS2 (`C:\msys64`) following the repo's build instructions, recording the commands; copy PortableGit 2.56.1 to `poc/mxc-feasibility/git/` and replace its `usr\bin\msys-2.0.dll`; then run `s4.py`.
   - S5: start `sbx/proxy.py` on the host with each preset's allowlist, then run `s5.py`.
   - S6: proxy with preset `all`; `s6.py` runs pip, NuGet, Playwright, then the SSH handshake via each network route.
   - S7: `s7.py` launches `claude.exe` in the S2 harness (TUI check), then `claude -p` with the fixed prompt.
   - S8: `s8.py` launches containers A and B concurrently and runs the parity checks.
   - S9: `s9.py` starts the heartbeat session and checks the log after 8 h; then a second session for the console-close and sleep/resume observations (sleep via `rundll32 powrprof.dll,SetSuspendState 0,1,0`, wake by the owner or a wake timer).
5. After any `blocker` outside S4, stop and go to write-up.

## Artifacts

- Run root: `C:\Users\michael\code\experiments_output\experiment-feasibility\`
- Run dir naming: `s<stage>_<shell or workload>[_r<rung>|_<preset>|_<route>]_rep<i>`, e.g. `s1_cmd_r2_rep1`, `s3_msvc_rep2`, `s6_ssh_proxycommand_rep1`.
- Heavy artifacts: patched `msys-2.0.dll` plus portable Git copy (~400 MB, once, under `poc/mxc-feasibility/git/`, gitignored); msys2-runtime build tree (~1 GB, once, under the run root); Playwright Chromium (~150 MB, in the workspace); build outputs of samples (small).

## Total budget estimate

- Runs: each takes seconds to minutes; the cost is writing drivers and samples and debugging failures.
- Agent time: ~21 hours if every stage passes (sum of estimates); up to ~42 hours worst case with every timebox used. Plus 8 h of unattended wall time for S9.
- API cost: S7 only, a few Claude Code requests.

## What counts as an answer — committed before any data is seen

- Yes if: every stage S0–S9 ends `pass` or `workaround`, with S1's chosen rung keeping 83 and 84 DENIED and S4's fork reliability at 300/300 on every pattern.
- No for now if: S4 ends `blocker`, and every other stage ends `pass` or `workaround` with `pwsh` as the shell, including S7's Claude Code task. Means: everything but Git Bash works; the rework waits on a working MSYS runtime.
- No if: any stage other than S4 ends `blocker`; or S7 can't complete the task with any available shell.
- Fortran `not run` doesn't change the answer; results list it as open until run.
- Time to prompt and build time ratio don't change the answer; report them. Flag a time to prompt median above 3 s, or a build time ratio above 1.5, as concerns for the spec.

## Out of scope

- Comparing C# with Rust — the language is decided.
- The TUI (Terminal.Gui port), install/uninstall flows, config format — spec work after this.
- Authenticated package feeds (Azure DevOps Artifacts) — nuget.org and PyPI only.
- Credentials: choosing which credentials to grant (SSH keys, git push, Git Credential Manager, `ssh-agent`) — a later design question; the experiment runs without them.
- GPU, DirectX, OpenGL.
- Attaching a debugger from outside the container.
- Running for days, and surviving a reboot — S9's 8 h stands in for long runs.
- Company network: SMB shares, LAN licence servers, internal services.
- Claude extras: MCP servers, hooks, OAuth login.
- MXC telemetry behaviour and opt-out.
- Other Windows builds, Windows Server, ARM64.
- Multi-session attach (tests 117–119) and start reconciliation (111–116) — they change shape under MXC; spec decides them.
- Security review of the patched msys2-runtime beyond "grants only the container's own SID" (already chosen in `specs/mxc/research.md`).
