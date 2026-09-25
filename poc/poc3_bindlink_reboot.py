"""PoC 3 — Bind link persistence across reboot.

Validates:
  (a) whether a BfSetupFilter mapping survives a reboot;
  (b) how an unprivileged process tells a mapping is live.

Liveness methods checked, per link:
  - ino    — os.stat(virtual).st_ino/st_dev equal the backing dir's. A live
             link resolves to the backing dir; a dead one is the empty
             placeholder directory with its own file ID.
  - marker — a file only the backing dir holds is visible through the
             virtual path (PoC link only).

Links checked: the PoC's own link, plus every real sandbox mount found in
%LOCALAPPDATA%\\sbx\\mounts (created by `sbx create`).

Each check runs twice: in this process, and — when this process is
elevated — again while impersonating a filtered copy of its token
(Administrators deny-only, LUA_TOKEN, DISABLE_MAX_PRIVILEGE). A LIMITED
scheduled task was tried first but stayed "Queued" after the reboot.

Usage (elevated for setup/cleanup):
  python poc3_bindlink_reboot.py setup     # create the PoC link, record boot time, run check
  (reboot)
  python poc3_bindlink_reboot.py check     # verify a reboot happened, report liveness
  python poc3_bindlink_reboot.py cleanup   # remove the PoC link and scratch dir
"""

import ctypes
import json
import os
import subprocess
import sys
import time

sys.path.insert(0, os.path.dirname(__file__))
import winapi

SCRATCH_DIR = r"C:\sbx-poc3"
BACKING_DIR = rf"{SCRATCH_DIR}\backing"
VIRTUAL_DIR = rf"{SCRATCH_DIR}\virtual"
STATE_FILE = rf"{SCRATCH_DIR}\state.json"
MARKER = "marker.txt"
SBX_MOUNTS = os.path.join(os.environ.get("LOCALAPPDATA", ""), "sbx", "mounts")
SBX_HOME = r"C:\Users\sbx-user"


def log(tag, msg):
    print(f"[{tag:5s}] {msg}")


def boot_time():
    """Seconds since the epoch at last boot, rounded to absorb jitter."""
    ctypes.windll.kernel32.GetTickCount64.restype = ctypes.c_uint64
    uptime = ctypes.windll.kernel32.GetTickCount64() / 1000
    return round(time.time() - uptime, -1)


def links():
    """(label, virtual, backing) for the PoC link and every sbx mount."""
    found = [("poc", VIRTUAL_DIR, BACKING_DIR)]
    if os.path.isdir(SBX_MOUNTS):
        for name in sorted(os.listdir(SBX_MOUNTS)):
            sandbox = name.removesuffix(".json")
            with open(os.path.join(SBX_MOUNTS, name), encoding="utf-8") as f:
                for m in json.load(f):
                    virtual = os.path.join(SBX_HOME, sandbox, m["target"])
                    found.append((f"sbx:{sandbox}/{m['target']}", virtual, m["source"]))
    return found


def probe():
    """One result dict per link, from this process's point of view."""
    results = []
    for label, virtual, backing in links():
        r = {"link": label, "virtual": virtual, "backing": backing}
        try:
            v, b = os.stat(virtual), os.stat(backing)
            r["ino"] = (v.st_ino, v.st_dev) == (b.st_ino, b.st_dev)
        except OSError as e:
            r["ino"] = f"{type(e).__name__} {getattr(e, 'winerror', '')}"
        if label == "poc":
            try:
                r["marker"] = os.path.exists(os.path.join(virtual, MARKER))
            except OSError as e:
                r["marker"] = f"{type(e).__name__}"
        results.append(r)
    return results


def probe_unprivileged():
    """Run probe() while impersonating a filtered, non-admin copy of our token."""
    from ctypes import wintypes as w

    class SID_AND_ATTRIBUTES(ctypes.Structure):
        _fields_ = [("Sid", ctypes.c_void_p), ("Attributes", w.DWORD)]

    advapi32 = ctypes.WinDLL("advapi32", use_last_error=True)
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel32.GetCurrentProcess.restype = w.HANDLE
    advapi32.OpenProcessToken.argtypes = [w.HANDLE, w.DWORD, ctypes.POINTER(w.HANDLE)]
    TOKEN_ALL_ACCESS, DISABLE_MAX_PRIVILEGE, LUA_TOKEN = 0xF01FF, 0x1, 0x4

    token = w.HANDLE()
    if not advapi32.OpenProcessToken(kernel32.GetCurrentProcess(), TOKEN_ALL_ACCESS, ctypes.byref(token)):
        raise ctypes.WinError(ctypes.get_last_error())
    admins = ctypes.c_void_p()
    advapi32.ConvertStringSidToSidW("S-1-5-32-544", ctypes.byref(admins))
    deny = SID_AND_ATTRIBUTES(admins, 0)
    filtered = w.HANDLE()
    if not advapi32.CreateRestrictedToken(
        token, LUA_TOKEN | DISABLE_MAX_PRIVILEGE, 1, ctypes.byref(deny),
        0, None, 0, None, ctypes.byref(filtered),
    ):
        raise ctypes.WinError(ctypes.get_last_error())
    if not advapi32.ImpersonateLoggedOnUser(filtered):
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        try:  # control: an admin-only dir must be denied, or the filter didn't take
            os.listdir(r"C:\Windows\System32\config")
            log("WARN", "filtered token can read an admin-only dir — not unprivileged")
        except PermissionError:
            pass
        return probe()
    finally:
        advapi32.RevertToSelf()
        kernel32.CloseHandle(filtered)
        kernel32.CloseHandle(token)


def report(title, results):
    print(f"\n{title}")
    for r in results:
        marker = f"  marker={r['marker']}" if "marker" in r else ""
        print(f"  {r['link']:32s} ino_match={r['ino']}{marker}")
        print(f"  {'':32s} {r['virtual']} -> {r['backing']}")


def check():
    if not os.path.exists(STATE_FILE):
        sys.exit("ERROR: no state file — run setup first.")
    with open(STATE_FILE, encoding="utf-8") as f:
        state = json.load(f)
    now = boot_time()
    rebooted = abs(now - state["boot_time"]) > 60
    log("INFO", f"boot time at setup {time.ctime(state['boot_time'])}, now {time.ctime(now)}"
                f" -> {'REBOOTED' if rebooted else 'same boot'}")
    report(f"Probe as this process (elevated={winapi.is_elevated()}):", probe())
    if winapi.is_elevated():
        report("Probe unprivileged (filtered token, Administrators deny-only):", probe_unprivileged())


def setup():
    if not winapi.is_elevated():
        sys.exit("ERROR: setup must run elevated (admin).")
    winapi.remove_bind_link(VIRTUAL_DIR)
    os.makedirs(BACKING_DIR, exist_ok=True)
    os.makedirs(VIRTUAL_DIR, exist_ok=True)
    with open(os.path.join(BACKING_DIR, MARKER), "w") as f:
        f.write("only in backing")
    winapi.create_bind_link(VIRTUAL_DIR, BACKING_DIR)
    log("OK", f"Bind link: {VIRTUAL_DIR}  ->  {BACKING_DIR} (BfSetupFilter, flags 0)")
    with open(STATE_FILE, "w", encoding="utf-8") as f:
        json.dump({"boot_time": boot_time()}, f)
    log("OK", f"State recorded in {STATE_FILE}")
    check()
    print("\nNow reboot, then run: python poc3_bindlink_reboot.py check")


def cleanup():
    if not winapi.is_elevated():
        sys.exit("ERROR: cleanup must run elevated (admin).")
    winapi.remove_bind_link(VIRTUAL_DIR)
    subprocess.run(["cmd", "/c", "rmdir", "/s", "/q", SCRATCH_DIR], capture_output=True)
    log("OK", "Cleanup done.")


def main():
    cmd = sys.argv[1] if len(sys.argv) > 1 else ""
    if cmd in ("setup", "check", "cleanup"):
        globals()[cmd]()
    else:
        sys.exit(__doc__)


if __name__ == "__main__":
    main()
