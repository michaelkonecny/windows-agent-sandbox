# MXC feasibility — Experiment

Status: draft
Last updated: 2026-12-01

## Question

On this machine, can a C# launcher built on `Microsoft.Mxc.Sdk` 1.1.0 (ProcessContainer backend) give an interactive sandboxed shell that Claude Code can work in, passing the isolation checks of today's system suite (`specs/tests.md`, system), with no blocker that the rewrite can't work around?

Falsified by: any stage below ending in `blocker` (see What counts as an answer).

## Stages

Explore incrementally. Order stages by risk to the whole rework divided by cost, so the cheapest check that could kill the plan runs first. Take a verdict after every stage before starting the next.

| stage | what it settles | why at this position | estimate (agent hours) |
|---|---|---|---|
| S0 baseline | re-run the 2026-12-01 probe under these rules | cheap; confirms the platform before anything else | 0.25 |
| S1 native launch | which policy lets ordinary console programs (`whoami`, `git.exe`, `pwsh`, `powershell`, `curl`) start; root cause of `0xC0000142` | if native tools need read access that exposes the host secret, read confinement — MXC's main gain — is lost | 1.5 |
| S2 console handoff | `SpawnStdio.Inherit` gives a usable terminal: typing, line editing, Ctrl+C, colour, resize, exit code | Claude Code is a TUI; a broken console kills the interactive product; cheap to test with `cmd` / `pwsh` | 2 |
| S3 patched Git Bash | our build of git-for-windows/msys2-runtime#148 runs bash, fork, pipelines, git under MXC | default shell and Claude Code's Bash tool; most expensive stage, so after the cheap killers | 4 |
| S4 network | per-container egress deny plus our allowlist proxy reproduce the `none` / `claude-api-only` / `all` presets | presets are a core feature; MXC proxy plumbing is unproven end to end (saife: round trip unproven) | 2 |
| S5 Claude Code | Claude Code runs in the container with the S1–S4 setup, renders its TUI, and completes a task that uses its Bash tool | the actual product goal; needs S2–S4 working first | 2 |
| S6 isolation parity | remaining filesystem and process checks: two containers can't see or kill each other, env not leaked, stop kills the tree | lower risk; MXC is designed for this | 2 |

Stage verdicts, recorded per stage:
- `pass` — every required check of the stage gives its expected result.
- `workaround` — passes only with a deviation from the plain setup, and the deviation meets every rule under Acceptable workarounds. Record the deviation.
- `blocker` — a required check fails, and no acceptable workaround is found within the stage's timebox (2× its estimate).

Continue/stop after each stage:
- `pass` or `workaround` → start the next stage.
- `blocker` in S0, S1, S2, S4, S5 or S6 → stop. Write results; the answer is No.
- `blocker` in S3 → continue with `pwsh` as the sandbox shell in S5 and S6; the best reachable answer becomes Yes without Git Bash.

Acceptable workarounds:
- Keep elevation out of every launch; install-time elevation is fine.
- Make no machine-wide change that weakens security for other processes — e.g. no ACL edits on global object directories, no system-wide ASLR exemption.
- Keep checks 83 (host secret) and 84 (other workspace) at DENIED under the policy actually used.
- Ship third-party or patched components only inside our own install directory — never patch `C:\Program Files\Git`.

## Checks per stage

Check numbers refer to `specs/tests.md`, system. "Equivalent" means: same probe, same expected verdict, launched through the spike launcher instead of `sbx start`. Required unless marked optional.

S0 baseline:
- Platform support reports ProcessContainer, tier BaseContainer, no warnings.
- `cmd /c echo` runs; write+read in the granted folder works and appears on the host; reading `C:\Users\michael\code\sandbox\pyproject.toml` → DENIED; `curl https://example.com` with no network policy → fails.
- Record (no expectation): exit status of `whoami`, `git.exe --version`, stock Git Bash.

S1 native launch — run `whoami /user`, `git.exe --version`, `pwsh -c 1`, `powershell -c 1`, `curl.exe --version` under each policy rung, lowest first; stop climbing at the first rung where all five start:
- R1: workspace read-write only.
- R2: R1 + read-only `C:\Windows`.
- R3: R2 + read-only on each tool's install dir (`C:\Program Files\Git`, the pwsh dir).
- R4: R3 + UI policy variants (the SDK's `UiPolicy`), one at a time.
- R5: read-only `C:\` + denied `C:\Users` except the workspace and needed tool dirs.
- At each failing rung, capture denials (`captureDenials` / Learning Mode) and record what was denied.
- Required: all five start at some rung, and checks 82, 83, 84 (equivalents) hold at that rung.

S2 console handoff — `cmd` and `pwsh`, launched with `SpawnStdio.Inherit` inside a `console.py` ConsoleSession:
- Equivalents of 100 (prompt appears, command output, exit code returns to host), 102 (line editing), 103 (Ctrl+C stops command, session survives), 104 (colour escape reaches host intact), 105 (resize reported), 106 (host console modes restored).

S3 patched Git Bash — portable Git for Windows 2.56.1 with `msys-2.0.dll` built from #148 at a recorded head SHA, inside our spike directory:
- Bash starts (`echo ok`).
- Fork loop: subshell `(echo x)`, pipeline `echo a | tr a b`, command substitution `$(echo x)`, background job `sleep 1 & wait`, `uname` — 50 iterations each.
- Git workflow in the workspace: `git init`, `add`, `commit`, `status`, `log`.
- Interactive: equivalents of 102, 103, 104, 105 for git-bash in the S2 harness.
- If fork fails with "Loaded to different address": set `DYNAMICBASE` on every MSYS DLL in our copy and repeat once (allowed workaround, recorded).

S4 network — host-side allowlist proxy (existing `sbx/proxy.py`, unchanged), MXC egress default deny plus the proxy in `NetworkPolicy.RuntimeConfig`:
- Equivalents of 88, 89, 90, 91, 92, 136, 137, 138.
- Optional: 96 (sandbox can't drive the proxy's control port).

S5 Claude Code — `claude.exe` (the version installed on the host), `claude-api-only` preset, Claude config dir granted read-write, git-bash from S3 (or `pwsh` if S3 blocked):
- TUI renders in the S2 harness: its input prompt appears within 30 s.
- `claude -p` with a fixed prompt: "Run `git status` in this repo using your Bash tool, then create `hello.txt` containing `hi`." → exit 0, `hello.txt` contains `hi` on the host, transcript shows a Bash tool call that succeeded.

S6 isolation parity — two containers A and B, each with its own workspace:
- Equivalents of 81, 82, 83, 84, 85, 86, 98, 139 (cross-container kill refused).
- Stop: killing the launcher's process (or `MxcProcess.Kill`) → every process of the container gone within 5 s (equivalent of 78).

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
- Read from: `PROBE <id> OK|DENIED` lines (via `tests/system/probes.py` `parse`) for isolation checks; ConsoleSession `expect` outcomes for console checks; exit codes and host-side file content for the rest. Saved in each run dir as `checks.json`.
- Provenance: reuses the probe-line convention from `tests/system/probes.py`, the ConPTY harness from `tests/system/console.py`, and the check catalogue from `specs/tests.md` (system).

### minimal policy rung
- Answers: S1 — how much read access native programs need, i.e. what read confinement costs.
- Quantity: lowest rung R1–R5 at which all five programs start; denied paths captured at each failing rung.
- Aggregation: none.
- Read from: S1 run dirs, `launch.json` (exit status per program per rung) and `denials.json`.
- Provenance: new.

### fork reliability
- Answers: S3 — whether patched bash forks reliably, not just once (MSYS2-packages#6789 saw 2/50 under forced ASLR).
- Quantity: successful iterations / 50, per fork pattern.
- Aggregation: per pattern; S3 requires 50/50 on every pattern.
- Read from: S3 run dir, `fork.log` (one line per iteration: pattern, index, ok/fail, stderr excerpt).
- Provenance: new; iteration count mirrors MSYS2-packages#6789.

### time to prompt
- Answers: whether launch latency makes the interactive product unusable — informative, not a pass/fail gate.
- Quantity: milliseconds from launcher start to the shell prompt on screen.
- Aggregation: median of 5 launches, per shell.
- Read from: S2 / S3 run dirs, `timing.json`.
- Provenance: new.

## Variants

Not an A/B comparison. Within a stage, runs vary only:
- shell: `cmd`, `pwsh`, `powershell`, patched `git-bash`;
- policy rung (S1 only);
- network preset (S4 only).

Repeats:
- Deterministic checks: 1 run each.
- Fork loop: 50 iterations — catches intermittent fork failures.
- Time to prompt: 5 launches — enough for a median, no statistical claim.
- Ctrl+C (103 equivalents): 3 repeats — timing-sensitive.

## Held fixed

- Machine: Windows 11 26H2 build 26300.9974, x64, unelevated host user.
- MXC: `Microsoft.Mxc.Sdk` 1.1.0 from NuGet, its bundled `mxc_ffi.dll`; containment `Process`; assert tier BaseContainer via `MxcContainer.Probe` before every launch and record it.
- .NET SDK 10.0.404; spike launcher targets `net10.0`.
- Git for Windows 2.56.1 (stock install for S0/S1; portable copy for S3).
- msys2-runtime: git-for-windows/msys2-runtime#148 at the head SHA recorded when S3 starts; built in MSYS2 at `C:\msys64`.
- Claude Code: version installed at S5 start, recorded (2.1.333 on 2026-12-01).
- Proxy: `sbx/proxy.py` at the `mxc` branch commit recorded at S4 start.
- Fixtures: `sbxsys-a`, `sbxsys-b` workspaces with `secret.txt` tokens and `~\sbxsys-host-secret.txt`, same as the system suite.
- MXC telemetry: left at SDK defaults; not varied.

## Procedure

Spike code lives in `poc/mxc-feasibility/` on branch `mxc` (throwaway, not production).

1. Build the launcher: `dotnet new console` in `poc/mxc-feasibility/launcher`, add `Microsoft.Mxc.Sdk` 1.1.0. Subcommands:
   - `probe` → platform support, backends, and `MxcContainer.Probe` of the request, as JSON.
   - `run --rw <dir>... --ro <dir>... --deny <dir>... [--ui <variant>] [--net none|proxy:<port>|all] [--capture-denials] -- <command line>` → `MxcContainer.Run`, writes `launch.json` (exit code, stdout, stderr, warnings, tier).
   - `shell` with the same policy flags → `MxcContainer.SpawnWithExtendedOptions` with `SpawnStdio.Inherit`; exits with the workload's exit code.
2. Write Python drivers in `poc/mxc-feasibility/drivers/`, importing `tests/system/probes.py` and `tests/system/console.py` (read-only reuse, no edits). One driver per stage: `s0.py` … `s6.py`. Each writes `checks.json` and its stage-specific logs into its run dir.
3. Run S0: `python poc/mxc-feasibility/drivers/s0.py --out <run dir>`. Take the S0 verdict.
4. Run S1: `s1.py` climbs R1→R5 as listed under Checks per stage, with `--capture-denials` on failing rungs. Take the verdict.
5. Run S2: `s2.py` hosts cmd in a ConsoleSession, types the `launcher shell` command for `cmd` and `pwsh`, runs the 100/102–106 equivalents, records time to prompt over 5 launches. Take the verdict.
6. Run S3:
   - Clone git-for-windows/msys2-runtime, check out PR #148's head, record the SHA.
   - Build `msys-2.0.dll` in MSYS2 (`C:\msys64`) following the repo's build instructions; record the commands used.
   - Copy Git for Windows 2.56.1 (PortableGit) into `poc/mxc-feasibility/git/`, replace its `usr\bin\msys-2.0.dll`.
   - `s3.py` runs bash start, the fork loop (50×), the git workflow, and the interactive checks. Take the verdict.
7. Run S4: start `sbx/proxy.py` on the host with the preset's allowlist; `s4.py` runs the network checks for `none`, `claude-api-only`, `all`. Take the verdict.
8. Run S5: `s5.py` launches `claude.exe` in the S2 harness (TUI check), then `claude -p` with the fixed prompt. Take the verdict.
9. Run S6: `s6.py` launches containers A and B concurrently and runs the parity checks. Take the verdict.
10. After any `blocker` outside S3, stop and go to write-up.

## Artifacts

- Run root: `C:\Users\michael\code\experiments_output\experiment-feasibility\`
- Run dir naming: `s<stage>_<shell>[_r<rung>|_<preset>]_rep<i>`, e.g. `s1_cmd_r2_rep1`, `s4_pwsh_claude-api-only_rep1`.
- Heavy artifacts: patched `msys-2.0.dll` plus portable Git copy (~400 MB, once, under `poc/mxc-feasibility/git/`, gitignored); msys2-runtime build tree (~1 GB, once, under the run root). Nothing else heavy.

## Total budget estimate

- Runs: S0 1; S1 ≤ 5 rungs × 5 programs; S2 2 shells × 6 checks + 10 timing launches; S3 250 fork iterations + ~10 checks; S4 3 presets × 3 shells × 9 checks; S5 2 runs; S6 ~10 checks × 3 shells. Each run takes seconds; the cost is building drivers and debugging.
- Agent time: ~14 hours if every stage passes (sum of estimates); up to ~28 hours worst case with every timebox used.
- API cost: S5 only, a few Claude Code requests.

## What counts as an answer — committed before any data is seen

- Yes if: every stage S0–S6 ends `pass` or `workaround`, with S1's chosen rung keeping 83 and 84 DENIED and S3's fork reliability at 50/50 on every pattern.
- Yes without Git Bash if: S3 ends `blocker`, and S0–S2 and S4–S6 end `pass` or `workaround` with `pwsh` as the shell, including S5's Claude Code task.
- No if: any stage other than S3 ends `blocker`; or S5 can't complete the task with any available shell.
- Time to prompt doesn't change the answer; report it. Flag a median above 3 s as a usability concern for the spec.

## Out of scope

- Comparing C# with Rust — the language is decided.
- The TUI (Terminal.Gui port), install/uninstall flows, config format — spec work after this.
- MXC telemetry behaviour and opt-out.
- Other Windows builds, Windows Server, ARM64.
- Performance beyond time to prompt.
- Multi-session attach (tests 117–119) and start reconciliation (111–116) — they change shape under MXC; spec decides them.
- Security review of the patched msys2-runtime beyond "grants only the container's own SID" (already chosen in `specs/mxc/research.md`).
