# Claude Code issue — draft and repro

Draft issue for [anthropics/claude-code](https://github.com/anthropics/claude-code/issues): `/voice` crashes `claude.exe` under strict handle checks, because the audio module passes a thread ID to `SetThreadPriority`. It's the gap the [`claude-voice`](../spec.md) workaround routes around. Not posted yet.

Terms:
- Strict handle checks: the Windows process mitigation `PROCESS_CREATION_MITIGATION_POLICY_STRICT_HANDLE_CHECKS_ALWAYS_ON`; an invalid handle passed to the kernel raises `STATUS_INVALID_HANDLE` (`0xC0000008`) instead of returning an error. MXC process containers run with it on.

Files:
- `issue.md` — the issue: title and body, ready to paste.
- `repro/strict_handles.py` — starts a program with strict handle checks on (`--off`: without), prints its exit code. No sandbox needed.
- `output/repro-run.txt` — the repro run, both ways.

## Findings — status

Measured 2026-12-24 to 2026-12-27 on Windows 11 build 26300.10251, Claude Code 2.1.358.

| claim | status | evidence |
| --- | --- | --- |
| `/voice` crashes `claude.exe` with `0xC0000008` under strict handle checks | reproduced, sandbox and plain host | `output/repro-run.txt`; spec, Evidence |
| Without them voice works | reproduced | `output/repro-run.txt` (`--off`) |
| Crash raised from `SetThreadPriority` called by the audio module's thread start | observed in a debugger, container | spec, Evidence |
| The call passes `GetCurrentThreadId()` as the handle | disassembly of the extracted module | `issue.md`, Diagnosis |
| Failing only that call with `ERROR_INVALID_HANDLE` is enough for voice to work | reproduced, container | spec, Evidence |
| The module uses `cpal` | inferred from strings; not confirmed | — |
