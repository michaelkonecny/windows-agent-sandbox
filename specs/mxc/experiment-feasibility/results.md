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

## Readings

### Stage verdicts

| stage | verdict | required checks passed / total | deviation used (workaround only) |
| --- | --- | --- | --- |
| S0 baseline | pass | 5/5 (rep1 and rep2) | — |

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

## Deviations from the approved design

- S0 rep2 adds one validity control not in the design: the same `findstr` probe on a granted file, recorded, not required. Doesn't change S0's checks or verdict. Rep1 kept as run as designed.
- Spike code in `poc/mxc-feasibility/` sits on branch `mxc` but is untracked — `poc/` is gitignored in this repo, like the earlier pocs. Not committed.

## Answer

Pending — S0 of S0–S9 done.
