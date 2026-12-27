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
