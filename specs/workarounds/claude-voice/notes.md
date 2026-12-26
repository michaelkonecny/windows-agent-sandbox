# claude-voice — implementation notes

## Deviations

- No feature `plan.md`: the spec's "How it is implemented" served as the plan, under the rules of the central `specs/plan.md` (test-first, one commit per logical change).
- Launcher: a path with a folder also gets `.exe` appended when the file is missing and has no extension — git-bash's `type -p claude` names `claude.exe` without it, so the shim hands the launcher `…\claude`. Spec and E106 updated (`def28c9`).
- E77: the shim passes bash's own path for `claude`; MSYS converts it to a Windows path only when the launcher is native. The test's fake launcher is a bash script, so it checks the POSIX path. Spec wording updated (`def28c9`).
- S91: the probe is the stand-in Claude (`tests/Sbx.FakeClaude`) with `--stp-probe`; off, bash reports the `0xC0000008` exit as a status of its own, so git-bash checks only "not 0".
- E106 uses the stand-in Claude as its argument-echo program: `Sbx.Engine.Tests` now references `Sbx.FakeClaude`, so `claude.exe` lands beside the test assembly.

## Test results (2026-12-26)

- Unit: `Sbx.Engine.Tests` 436 passed, 1 skipped; `Sbx.Tests` 119 passed; native tests (E107, E108 and the rest) pass.
- System: S91 passes for git-bash, powershell, pwsh; S90 passes for all four shells.
- S91 cmd fails — pre-existing, not this change: in a cmd session every `doskey` definition prints `Invalid macro definition.`, the old settings-only macro included, so the existing S77 cmd fails the same way. Seen typed by hand in the session too; the same macros work on the host (redirected or in a ConPTY) and in a bare MXC container whose console MXC creates. Likely cause, unverified: an AppContainer process can't add console aliases to the console it inherits. The settings-only macro text is unchanged (E33).

## Follow-ups

- Fix cmd's `claude` macro in sandboxes (see Test results): doskey fails in every cmd session, so neither the status line tag nor `claude-voice` reaches cmd's `claude`. Needs its own investigation and spec change (e.g. a `claude.cmd` despite its Ctrl+C prompt, or defining the alias from outside the container).

- Report upstream: Claude Code's audio module calls `SetThreadPriority(GetCurrentThreadId(), THREAD_PRIORITY_TIME_CRITICAL)` — should be `GetCurrentThread()`. Drop the workaround once fixed.
- Mic: any sandbox process records the default mic (spec, Known limitations). No MXC setting found that blocks it; ask MXC whether a ProcessContainer should get mic access without the `microphone` capability.
- npm installs of Claude Code (`claude.cmd` → `node.exe`) aren't covered — the launcher starts non-`.exe` programs without the DLL.
- Seen during the investigation, not followed up: under a scripted ConPTY, the installed sbx 0.1.0's git-bash session ran `claude` in print mode ("no stdin data received"); cmd was fine. May be specific to that harness.
