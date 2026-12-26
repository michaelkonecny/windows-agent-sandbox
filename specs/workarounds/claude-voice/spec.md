# Workaround `claude-voice`

Goal: Claude Code's voice dictation (`/voice`) works in the sandbox instead of crashing Claude Code.

Listed in [spec](../../spec.md), Workarounds. Evidence: Evidence, below.

## What it fixes

- Gap: MXC turns on strict handle checking in every container process, locked on — using an invalid handle raises `STATUS_INVALID_HANDLE` (`0xC0000008`) instead of returning an error. No MXC policy setting turns it off.
- Trigger: Claude Code's native audio module (`audio-capture.node`, Rust, WASAPI; embedded in `claude.exe`) starts its recording thread with `SetThreadPriority(GetCurrentThreadId(), THREAD_PRIORITY_TIME_CRITICAL)` — a thread ID where a thread handle belongs.
- Symptom: on the host the call fails with `ERROR_INVALID_HANDLE` and recording goes on at normal priority; in the container it raises, and `claude.exe` exits with `0xC0000008` the moment recording starts.
- Remove when: Claude Code passes a real handle (`GetCurrentThread()`), or MXC stops enforcing strict handle checks.

## How it fixes it

- `claude.exe` started through sbx's `claude` (see [spec](../../spec.md), Claude Code status line) runs with the workaround-hooks DLL loaded.
- In an AppContainer process, `SetThreadPriority` called with a handle equal to the calling thread's ID returns `FALSE` with `ERROR_INVALID_HANDLE`, without calling Windows — what the host returns. Every other call goes through unchanged.
- Notes:
  - Recording thread keeps normal priority, as on the host.
  - A real handle that happens to equal the caller's thread ID is refused too. Both are multiples of 4; taken as rare enough — the hook only runs in `claude.exe`.
  - Covers the native install (`claude.exe`) only. An npm install (`claude.cmd` → `node.exe`) starts as before, without the DLL.
  - Claude started another way (full path, another program, a cmd batch file, cmd's launch command) misses it, as it misses the status line tag.
  - Leaves the mic gap as is: any sandbox process can record the default mic, workaround or not (see [spec](../../spec.md), Known limitations).

## How it is implemented

- [workaround-hooks DLL](../workaround-hooks-dll-spec.md), switched on by `claude-voice` in `SBX_WORKAROUND_HOOKS`; loaded into `claude.exe` by the launcher, not as a CLR profiler.
- Launcher `workaround-hooks\x64\with-hooks.exe`:
  - Function: starts a program with the x64 workaround-hooks DLL loaded (Detours `DetourCreateProcessWithDllsW`), waits for it, exits with its exit code.
  - Usage: `with-hooks.exe <program> [arguments...]`. No folder in `<program>` → found on `PATH`, `.exe` appended when it has no extension (`SearchPathW`). With a folder → as given, or with `.exe` appended when that file is missing and the name has no extension — git-bash names `claude.exe` without it.
  - Not found → `with-hooks: <program>: not found` on stderr, exit code 127.
  - Not an `.exe` (`.cmd`, `.bat`, …) → started as-is, without the DLL.
  - Command line: each argument quoted by the MSVC rules (spaces, quotes, trailing backslashes survive).
  - Console: inherited; ignores Ctrl+C and Ctrl+Break itself, so the child alone handles them.
  - Start fails → `with-hooks: <program>: <Windows message>` on stderr, exit code 126.
- `src/workaround-hooks/workaround-hooks.cpp`:
  - `DllMain` (process attach): when loaded by the launcher (`DetourRestoreAfterWith` finds its payload), in an AppContainer, with `claude-voice` in `SBX_WORKAROUND_HOOKS` → attaches `HookSetThreadPriority` on `kernelbase!SetThreadPriority`. Loaded as a CLR profiler → `DllMain` attaches nothing; the profiler path is unchanged.
  - Exports ordinal 1 — Detours requires it of an injected DLL.
- `src/workaround-hooks/thread_id_handle.h`: `IsOwnThreadId(HANDLE, DWORD)` — the handle's value equals the thread ID; pseudo-handles (`GetCurrentThread()` = -2) never do.
- `src/workaround-hooks/with-hooks.cpp`: the launcher; `src/workaround-hooks/command_line.h`: `QuoteArgument` (MSVC rules).
- Engine: `Workaround.ClaudeVoice`; `SBX_CLAUDE_LAUNCHER` = the launcher's path (see [spec](../../spec.md), Session environment); the wrappers put it in front of `claude`.
- Log (`SBX_WORKAROUND_HOOKS_LOG=1`): `thread-priority #n refused: thread id <id> as handle`.
- Tests: `tests/workaround-hooks/thread_id_handle_test.cpp` (E107), `tests/workaround-hooks/command_line_test.cpp` (E108); E80, E81, E82, E33, E77, E78, E106, S91.

## Evidence

Investigated 2026-12-24 to 2026-12-26, Claude Code 2.1.358, Windows 11 26300, Hyper-V VM with the host mic passed through (Enhanced Session).

- `/voice` in a sandbox (`claude-api-only`, cmd): `claude.exe` exits with `0xC0000008` right after `[voice] handleKeyEvent: idle, starting recording session immediately`; same in a bare MXC container, with and without the `microphone` capability.
- On the host: `audio-capture-napi loaded` → WebSocket to `wss://api.anthropic.com/api/ws/speech_to_text/voice_stream` → transcript.
- Container processes: `ProcessStrictHandleCheckPolicy` = `RaiseExceptionOnInvalidHandleReference` and `HandleExceptionsPermanentlyEnabled` both 1; host processes: both 0.
- Debugger on the sandboxed `claude.exe`: first-chance `0xC0000008` at `ntdll!KiRaiseUserExceptionDispatcher`, called from `KernelBase!SetThreadPriority`, called from the audio module's thread start; disassembly there: `call GetCurrentThreadId` → `mov ecx, eax` → `mov edx, 0xf` → `call SetThreadPriority`.
- Same debugger continuing only that exception (the call returns `FALSE`, as on the host): recording, 2264 audio chunks streamed through the sandbox's proxy (`allow CONNECT api.anthropic.com:443`), spoken prompt transcribed, Claude answered it.
- Mic: a ProcessContainer with no capabilities records the default mic (winmm), byte-identical to one granted `microphone`.
