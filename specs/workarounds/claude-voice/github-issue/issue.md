# Draft issue for anthropics/claude-code

Target: https://github.com/anthropics/claude-code/issues (new issue). Public; can be posted as is. Everything below the line is the issue: title first, then the body. The script block is a copy of `repro/strict_handles.py`; re-paste it after changing that file.

---

**Title:** [Windows] `/voice` crashes claude.exe (0xC0000008) under strict handle checks: audio module passes a thread ID to `SetThreadPriority`

**Body:**

On Windows, holding the push-to-talk key in `/voice` kills `claude.exe` with exit code `0xC0000008` (`STATUS_INVALID_HANDLE`) whenever the process runs with strict handle checks on. Sandboxes turn that mitigation on: inside Microsoft's MXC process containers (AppContainer-based), voice dictation can't be used at all.

Cause: when the native audio module (`audio-capture.node`, embedded in `claude.exe`) starts its recording thread, it calls

```
SetThreadPriority(GetCurrentThreadId(), THREAD_PRIORITY_TIME_CRITICAL)
```

passing a thread ID where `SetThreadPriority` takes a thread handle. Without strict handle checks Windows rejects the call with `ERROR_INVALID_HANDLE` and recording goes on at normal priority, so it goes unnoticed. With strict handle checks on, the invalid handle raises an exception and the process dies. The fix is one line: pass `GetCurrentThread()` (the current thread's pseudo-handle) instead.

**Environment**
- Claude Code 2.1.358, native install (`claude.exe`)
- Windows 11, build 10.0.26300.10251, x64
- Signed in with a claude.ai account; voice mode on, hold mode

**Steps to reproduce** (no sandbox needed)

1. Save `strict_handles.py` (below; Python 3, standard library only). It starts a program in the current console with `PROCESS_CREATION_MITIGATION_POLICY_STRICT_HANDLE_CHECKS_ALWAYS_ON` and prints its exit code.
2. In a terminal: `python strict_handles.py claude`
3. Hold Space at the prompt to dictate.

**Expected:** `listening…`, then the transcript, as without the mitigation (`python strict_handles.py --off claude` behaves exactly like that).

**Actual:** Claude Code exits immediately, before `listening…`:

```
[strict_handles] strict handle checks on; exit code 0xC0000008
```

With `--debug-file`, the last line logged is `[voice] handleKeyEvent: idle, starting recording session immediately`; without strict handle checks the next one would be `[voice] audio-capture-napi loaded in …ms`.

**Diagnosis**

A debugger attached to `claude.exe` inside an MXC process container (where the same crash happens) catches a first-chance `0xC0000008` in `ntdll!KiRaiseUserExceptionDispatcher`, called from `KernelBase!SetThreadPriority`, called from the audio module's recording-thread start. Disassembly of the module extracted from 2.1.358 at that call site (offsets in the embedded `audio-capture.node`):

```
+0xb6d0  call qword ptr [GetCurrentThreadId]
+0xb6d6  mov  ecx, eax                    ; thread ID as hThread
+0xb6d8  mov  edx, 0xf                    ; THREAD_PRIORITY_TIME_CRITICAL
+0xb6dd  call qword ptr [SetThreadPriority]
```

Making only that call fail with `ERROR_INVALID_HANDLE` instead of raising (what Windows does without strict handle checks) is enough: in the container, voice then records, streams, transcribes and submits normally.

Side effect without strict handle checks: thread IDs and handles are both multiples of 4, so when the thread ID happens to equal an open handle's value in the process, the call changes the priority of whatever that handle refers to.

**Suggested fix:** `SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_TIME_CRITICAL)`. The module's strings suggest Rust with `cpal`; if the call comes from a dependency, the same fix applies there.

<details><summary><code>strict_handles.py</code></summary>

```python
"""Run a program with strict handle checks always on, in this console; print its exit code.

Usage: python strict_handles.py [--off] <program> [arguments...]

Strict handle checks (PROCESS_CREATION_MITIGATION_POLICY_STRICT_HANDLE_CHECKS_ALWAYS_ON) make Windows raise
STATUS_INVALID_HANDLE (0xC0000008) when the process passes an invalid handle to the kernel, instead of returning
ERROR_INVALID_HANDLE. Sandboxes turn this on (e.g. Microsoft's MXC process containers). --off: same launch without it.
Python 3, standard library only, Windows x64.
"""
import ctypes
import subprocess
import sys
from ctypes import wintypes as W

k = ctypes.WinDLL("kernel32", use_last_error=True)

EXTENDED_STARTUPINFO_PRESENT = 0x00080000
PROC_THREAD_ATTRIBUTE_MITIGATION_POLICY = 0x00020007
STRICT_HANDLE_CHECKS_ALWAYS_ON = 0x00000001 << 24
INFINITE = 0xFFFFFFFF


class STARTUPINFOW(ctypes.Structure):
    _fields_ = [("cb", W.DWORD), ("lpReserved", W.LPWSTR), ("lpDesktop", W.LPWSTR), ("lpTitle", W.LPWSTR),
                ("dwX", W.DWORD), ("dwY", W.DWORD), ("dwXSize", W.DWORD), ("dwYSize", W.DWORD),
                ("dwXCountChars", W.DWORD), ("dwYCountChars", W.DWORD), ("dwFillAttribute", W.DWORD),
                ("dwFlags", W.DWORD), ("wShowWindow", W.WORD), ("cbReserved2", W.WORD),
                ("lpReserved2", ctypes.c_void_p), ("hStdInput", W.HANDLE), ("hStdOutput", W.HANDLE),
                ("hStdError", W.HANDLE)]


class STARTUPINFOEXW(ctypes.Structure):
    _fields_ = [("StartupInfo", STARTUPINFOW), ("lpAttributeList", ctypes.c_void_p)]


class PROCESS_INFORMATION(ctypes.Structure):
    _fields_ = [("hProcess", W.HANDLE), ("hThread", W.HANDLE), ("dwProcessId", W.DWORD), ("dwThreadId", W.DWORD)]


k.InitializeProcThreadAttributeList.argtypes = [ctypes.c_void_p, W.DWORD, W.DWORD, ctypes.POINTER(ctypes.c_size_t)]
k.UpdateProcThreadAttribute.argtypes = [ctypes.c_void_p, W.DWORD, ctypes.c_size_t, ctypes.c_void_p, ctypes.c_size_t,
                                        ctypes.c_void_p, ctypes.c_void_p]
k.CreateProcessW.argtypes = [W.LPCWSTR, W.LPWSTR, ctypes.c_void_p, ctypes.c_void_p, W.BOOL, W.DWORD, ctypes.c_void_p,
                             W.LPCWSTR, ctypes.c_void_p, ctypes.POINTER(PROCESS_INFORMATION)]
k.WaitForSingleObject.argtypes = [W.HANDLE, W.DWORD]
k.GetExitCodeProcess.argtypes = [W.HANDLE, ctypes.POINTER(W.DWORD)]
k.CloseHandle.argtypes = [W.HANDLE]


def main() -> int:
    args = sys.argv[1:]
    strict = True
    if args and args[0] == "--off":
        strict, args = False, args[1:]
    if not args:
        print(__doc__)
        return 2
    command_line = ctypes.create_unicode_buffer(subprocess.list2cmdline(args))

    info = STARTUPINFOEXW()
    info.StartupInfo.cb = ctypes.sizeof(info)
    flags = 0
    if strict:
        size = ctypes.c_size_t()
        k.InitializeProcThreadAttributeList(None, 1, 0, ctypes.byref(size))
        attributes = ctypes.create_string_buffer(size.value)
        if not k.InitializeProcThreadAttributeList(attributes, 1, 0, ctypes.byref(size)):
            raise ctypes.WinError(ctypes.get_last_error())
        policy = ctypes.c_uint64(STRICT_HANDLE_CHECKS_ALWAYS_ON)
        if not k.UpdateProcThreadAttribute(attributes, 0, PROC_THREAD_ATTRIBUTE_MITIGATION_POLICY, ctypes.byref(policy),
                                           ctypes.sizeof(policy), None, None):
            raise ctypes.WinError(ctypes.get_last_error())
        info.lpAttributeList = ctypes.cast(attributes, ctypes.c_void_p)
        flags = EXTENDED_STARTUPINFO_PRESENT

    process = PROCESS_INFORMATION()
    if not k.CreateProcessW(None, command_line, None, None, False, flags, None, None, ctypes.byref(info),
                            ctypes.byref(process)):
        raise ctypes.WinError(ctypes.get_last_error())
    k.CloseHandle(process.hThread)
    k.WaitForSingleObject(process.hProcess, INFINITE)
    code = W.DWORD()
    k.GetExitCodeProcess(process.hProcess, ctypes.byref(code))
    k.CloseHandle(process.hProcess)
    print(f"\n[strict_handles] strict handle checks {'on' if strict else 'off'}; exit code 0x{code.value:08X}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
```

</details>
