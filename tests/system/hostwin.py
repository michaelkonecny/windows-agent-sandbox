"""Host-side Win32 queries for system tests (ctypes only — never imports sbx)."""
from __future__ import annotations

import ctypes
import subprocess
import winreg
from ctypes import wintypes

kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
advapi32 = ctypes.WinDLL("advapi32", use_last_error=True)

PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
SYNCHRONIZE = 0x00100000
TOKEN_QUERY = 0x0008
TokenUser = 1
TokenElevation = 20
JOB_OBJECT_QUERY = 0x0004
JobObjectBasicProcessIdList = 3
ERROR_ACCESS_DENIED = 5
WAIT_TIMEOUT = 0x102

kernel32.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
kernel32.OpenProcess.restype = wintypes.HANDLE
kernel32.GetCurrentProcess.restype = wintypes.HANDLE
kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
kernel32.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
kernel32.WaitForSingleObject.restype = wintypes.DWORD
kernel32.OpenJobObjectW.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.LPCWSTR]
kernel32.OpenJobObjectW.restype = wintypes.HANDLE
kernel32.QueryInformationJobObject.argtypes = [
    wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD,
    ctypes.POINTER(wintypes.DWORD),
]
advapi32.OpenProcessToken.argtypes = [
    wintypes.HANDLE, wintypes.DWORD, ctypes.POINTER(wintypes.HANDLE),
]
advapi32.GetTokenInformation.argtypes = [
    wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD,
    ctypes.POINTER(wintypes.DWORD),
]
advapi32.LookupAccountSidW.argtypes = [
    wintypes.LPCWSTR, ctypes.c_void_p, wintypes.LPWSTR,
    ctypes.POINTER(wintypes.DWORD), wintypes.LPWSTR,
    ctypes.POINTER(wintypes.DWORD), ctypes.POINTER(ctypes.c_int),
]


def _open_process(pid: int, access: int = PROCESS_QUERY_LIMITED_INFORMATION) -> int:
    h = kernel32.OpenProcess(access, False, pid)
    if not h:
        raise ctypes.WinError(ctypes.get_last_error())
    return h


def process_alive(pid: int) -> bool:
    h = kernel32.OpenProcess(SYNCHRONIZE, False, pid)
    if not h:
        # Access denied means it exists; anything else (invalid parameter) means gone.
        return ctypes.get_last_error() == ERROR_ACCESS_DENIED
    try:
        return kernel32.WaitForSingleObject(h, 0) == WAIT_TIMEOUT
    finally:
        kernel32.CloseHandle(h)


def _token_info(process: int, cls: int) -> ctypes.Array:
    tok = wintypes.HANDLE()
    if not advapi32.OpenProcessToken(process, TOKEN_QUERY, ctypes.byref(tok)):
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        size = wintypes.DWORD()
        advapi32.GetTokenInformation(tok, cls, None, 0, ctypes.byref(size))
        buf = ctypes.create_string_buffer(max(size.value, 4))
        if not advapi32.GetTokenInformation(tok, cls, buf, size, ctypes.byref(size)):
            raise ctypes.WinError(ctypes.get_last_error())
        return buf
    finally:
        kernel32.CloseHandle(tok)


def _elevated(process: int) -> bool:
    return bool(ctypes.c_uint32.from_buffer(_token_info(process, TokenElevation)).value)


def _owner(process: int) -> str:
    buf = _token_info(process, TokenUser)
    sid = ctypes.c_void_p.from_buffer(buf).value
    name = ctypes.create_unicode_buffer(256)
    domain = ctypes.create_unicode_buffer(256)
    n, d, use = wintypes.DWORD(256), wintypes.DWORD(256), ctypes.c_int()
    if not advapi32.LookupAccountSidW(
        None, sid, name, ctypes.byref(n), domain, ctypes.byref(d), ctypes.byref(use),
    ):
        raise ctypes.WinError(ctypes.get_last_error())
    return name.value


def current_elevated() -> bool:
    return _elevated(kernel32.GetCurrentProcess())


def process_owner(pid: int) -> str:
    h = _open_process(pid)
    try:
        return _owner(h)
    finally:
        kernel32.CloseHandle(h)


def process_elevated(pid: int) -> bool:
    h = _open_process(pid)
    try:
        return _elevated(h)
    finally:
        kernel32.CloseHandle(h)


def job_pids(job_name: str) -> list[int]:
    job = kernel32.OpenJobObjectW(JOB_OBJECT_QUERY, False, job_name)
    if not job:
        raise ctypes.WinError(ctypes.get_last_error())

    class PidList(ctypes.Structure):
        _fields_ = [
            ("assigned", wintypes.DWORD),
            ("listed", wintypes.DWORD),
            ("pids", ctypes.c_size_t * 256),
        ]

    info = PidList()
    try:
        if not kernel32.QueryInformationJobObject(
            job, JobObjectBasicProcessIdList, ctypes.byref(info),
            ctypes.sizeof(info), None,
        ):
            raise ctypes.WinError(ctypes.get_last_error())
    finally:
        kernel32.CloseHandle(job)
    return [info.pids[i] for i in range(info.listed)]


def uac_value(name: str) -> int | None:
    key = r"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"
    try:
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, key) as k:
            return winreg.QueryValueEx(k, name)[0]
    except FileNotFoundError:
        return None


def in_administrators() -> bool:
    """Current user is a member of BUILTIN\\Administrators (the unelevated
    token lists it as deny-only, which still counts)."""
    out = subprocess.run(
        ["whoami", "/groups", "/fo", "csv", "/nh"],
        capture_output=True, text=True, check=True,
    ).stdout
    return "S-1-5-32-544" in out


def account_sid(name: str) -> str | None:
    res = subprocess.run(
        ["powershell", "-NoProfile", "-Command",
         f"(New-Object System.Security.Principal.NTAccount('{name}'))"
         ".Translate([System.Security.Principal.SecurityIdentifier]).Value"],
        capture_output=True, text=True,
    )
    sid = res.stdout.strip()
    return sid if res.returncode == 0 and sid.startswith("S-1-") else None


def firewall_rules_for_sid(sid: str) -> list[str]:
    """Display names of firewall rules whose LocalUser SDDL mentions `sid`."""
    ps = (
        "Get-NetFirewallSecurityFilter -All"
        f" | Where-Object {{ $_.LocalUser -like '*{sid}*' }}"
        " | Get-NetFirewallRule | ForEach-Object { $_.DisplayName }"
    )
    res = subprocess.run(
        ["powershell", "-NoProfile", "-Command", ps],
        capture_output=True, text=True, check=True,
    )
    return [line.strip() for line in res.stdout.splitlines() if line.strip()]


def acl_mentions(path: str, sid: str) -> bool:
    out = subprocess.run(
        ["icacls", path], capture_output=True, text=True, check=True,
    ).stdout
    return sid in out


class PROCESSENTRY32W(ctypes.Structure):
    _fields_ = [
        ("dwSize", wintypes.DWORD), ("cntUsage", wintypes.DWORD),
        ("th32ProcessID", wintypes.DWORD), ("th32DefaultHeapID", ctypes.c_size_t),
        ("th32ModuleID", wintypes.DWORD), ("cntThreads", wintypes.DWORD),
        ("th32ParentProcessID", wintypes.DWORD), ("pcPriClassBase", ctypes.c_long),
        ("dwFlags", wintypes.DWORD), ("szExeFile", ctypes.c_wchar * 260),
    ]


kernel32.CreateToolhelp32Snapshot.argtypes = [wintypes.DWORD, wintypes.DWORD]
kernel32.CreateToolhelp32Snapshot.restype = wintypes.HANDLE
kernel32.Process32FirstW.argtypes = [wintypes.HANDLE, ctypes.POINTER(PROCESSENTRY32W)]
kernel32.Process32NextW.argtypes = [wintypes.HANDLE, ctypes.POINTER(PROCESSENTRY32W)]


def parent_pids() -> dict[int, int]:
    """pid → parent pid for every process (needs no access to them)."""
    snap = kernel32.CreateToolhelp32Snapshot(0x2, 0)  # TH32CS_SNAPPROCESS
    entry = PROCESSENTRY32W()
    entry.dwSize = ctypes.sizeof(entry)
    out = {}
    try:
        ok = kernel32.Process32FirstW(snap, ctypes.byref(entry))
        while ok:
            out[entry.th32ProcessID] = entry.th32ParentProcessID
            ok = kernel32.Process32NextW(snap, ctypes.byref(entry))
    finally:
        kernel32.CloseHandle(snap)
    return out


def profile_paths() -> dict[str, str]:
    """SID → profile directory, from the registry's ProfileList."""
    key = r"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList"
    out = {}
    with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, key) as k:
        for i in range(winreg.QueryInfoKey(k)[0]):
            sid = winreg.EnumKey(k, i)
            with winreg.OpenKey(k, sid) as sk:
                try:
                    out[sid] = winreg.QueryValueEx(sk, "ProfileImagePath")[0]
                except FileNotFoundError:
                    pass
    return out


READ_CONTROL = 0x00020000
SE_KERNEL_OBJECT = 6
DACL_SECURITY_INFORMATION = 4
advapi32.GetSecurityInfo.argtypes = [
    wintypes.HANDLE, ctypes.c_int, wintypes.DWORD, ctypes.c_void_p,
    ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p, ctypes.POINTER(ctypes.c_void_p),
]
advapi32.GetSecurityInfo.restype = wintypes.DWORD
advapi32.ConvertSecurityDescriptorToStringSecurityDescriptorW.argtypes = [
    ctypes.c_void_p, wintypes.DWORD, wintypes.DWORD,
    ctypes.POINTER(wintypes.LPWSTR), ctypes.c_void_p,
]
kernel32.LocalFree.argtypes = [ctypes.c_void_p]


def _dacl_sddl(handle: int) -> str:
    sd = ctypes.c_void_p()
    err = advapi32.GetSecurityInfo(
        handle, SE_KERNEL_OBJECT, DACL_SECURITY_INFORMATION,
        None, None, None, None, ctypes.byref(sd),
    )
    if err:
        raise ctypes.WinError(err)
    out = wintypes.LPWSTR()
    try:
        if not advapi32.ConvertSecurityDescriptorToStringSecurityDescriptorW(
            sd, 1, DACL_SECURITY_INFORMATION, ctypes.byref(out), None,
        ):
            raise ctypes.WinError(ctypes.get_last_error())
        return out.value
    finally:
        kernel32.LocalFree(sd)
        if out:
            kernel32.LocalFree(out)


def process_dacl(pid: int) -> str:
    h = _open_process(pid, READ_CONTROL | PROCESS_QUERY_LIMITED_INFORMATION)
    try:
        return _dacl_sddl(h)
    finally:
        kernel32.CloseHandle(h)


def process_token_dacl(pid: int) -> str:
    h = _open_process(pid)
    tok = wintypes.HANDLE()
    try:
        if not advapi32.OpenProcessToken(h, READ_CONTROL, ctypes.byref(tok)):
            raise ctypes.WinError(ctypes.get_last_error())
        try:
            return _dacl_sddl(tok)
        finally:
            kernel32.CloseHandle(tok)
    finally:
        kernel32.CloseHandle(h)


def children(pid: int) -> list[tuple[int, str]]:
    """(pid, exe name) of every live process whose parent is `pid`."""
    snap = kernel32.CreateToolhelp32Snapshot(0x2, 0)  # TH32CS_SNAPPROCESS
    entry = PROCESSENTRY32W()
    entry.dwSize = ctypes.sizeof(entry)
    out = []
    try:
        ok = kernel32.Process32FirstW(snap, ctypes.byref(entry))
        while ok:
            if entry.th32ParentProcessID == pid:
                out.append((entry.th32ProcessID, entry.szExeFile))
            ok = kernel32.Process32NextW(snap, ctypes.byref(entry))
    finally:
        kernel32.CloseHandle(snap)
    return out


class SHELLEXECUTEINFOW(ctypes.Structure):
    _fields_ = [
        ("cbSize", wintypes.DWORD), ("fMask", ctypes.c_ulong), ("hwnd", wintypes.HWND),
        ("lpVerb", wintypes.LPCWSTR), ("lpFile", wintypes.LPCWSTR),
        ("lpParameters", wintypes.LPCWSTR), ("lpDirectory", wintypes.LPCWSTR),
        ("nShow", ctypes.c_int), ("hInstApp", wintypes.HINSTANCE),
        ("lpIDList", ctypes.c_void_p), ("lpClass", wintypes.LPCWSTR),
        ("hkeyClass", wintypes.HKEY), ("dwHotKey", wintypes.DWORD),
        ("hIconOrMonitor", wintypes.HANDLE), ("hProcess", wintypes.HANDLE),
    ]


def run_elevated_python(code: str, timeout_ms: int = 60_000) -> None:
    """Run a Python snippet elevated (UAC `runas`; the VM elevates without a
    prompt) and wait for it. For host-side setup that needs admin."""
    import sys

    shell32 = ctypes.WinDLL("shell32", use_last_error=True)
    info = SHELLEXECUTEINFOW()
    info.cbSize = ctypes.sizeof(info)
    info.fMask = 0x40  # SEE_MASK_NOCLOSEPROCESS
    info.lpVerb = "runas"
    info.lpFile = sys.executable
    info.lpParameters = '-c "' + code.replace('"', '\\"') + '"'
    info.nShow = 0
    if not shell32.ShellExecuteExW(ctypes.byref(info)):
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        if kernel32.WaitForSingleObject(info.hProcess, timeout_ms) == WAIT_TIMEOUT:
            raise TimeoutError("elevated helper did not finish")
    finally:
        kernel32.CloseHandle(info.hProcess)


def remove_bind_link(virtual_path: str) -> None:
    """Remove a bind link, elevated — stands in for a reboot, which drops them all."""
    run_elevated_python(
        "import ctypes; "
        f"ctypes.WinDLL('bindfltapi.dll').BfRemoveMapping(None, {virtual_path!r})"
    )


def local_user(name: str) -> dict | None:
    """Get-LocalUser's view of an account, or None if it doesn't exist."""
    import json
    res = subprocess.run(
        ["powershell", "-NoProfile", "-Command",
         f"Get-LocalUser -Name '{name}' -ErrorAction SilentlyContinue | "
         "Select-Object Name, Description, @{n='PasswordExpires';e={[string]$_.PasswordExpires}}, "
         "UserMayChangePassword | ConvertTo-Json"],
        capture_output=True, text=True,
    )
    out = res.stdout.strip()
    return json.loads(out) if out else None


def group_members(group: str) -> list[str]:
    """Member names (no computer prefix) of a local group; [] if it's missing."""
    res = subprocess.run(
        ["powershell", "-NoProfile", "-Command",
         f"Get-LocalGroupMember -Group '{group}' -ErrorAction SilentlyContinue | "
         "ForEach-Object Name"],
        capture_output=True, text=True,
    )
    return [l.strip().rsplit("\\", 1)[-1] for l in res.stdout.splitlines() if l.strip()]


def hidden_from_sign_in(name: str) -> bool:
    key = r"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\SpecialAccounts\UserList"
    try:
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, key) as k:
            return winreg.QueryValueEx(k, name)[0] == 0
    except OSError:
        return False


def sbx_accounts() -> list[str]:
    """Local accounts named sbx-*."""
    res = subprocess.run(
        ["powershell", "-NoProfile", "-Command",
         "Get-LocalUser | Where-Object Name -like 'sbx-*' | ForEach-Object Name"],
        capture_output=True, text=True,
    )
    return [l.strip() for l in res.stdout.splitlines() if l.strip()]
