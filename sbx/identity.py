from __future__ import annotations

import json
import logging
import os
import re
import secrets
import shutil
import time
from pathlib import Path

from sbx import winapi
from sbx.errors import IdentityError

log = logging.getLogger(__name__)

# Every sandbox account is a member: the firewall rules, the runner access
# grants and the system-dir locks name the group, so they cover new sandboxes.
SANDBOX_GROUP = "sbx-users"
# The pre-2026-10 shared account. Only uninstall still looks for it, to
# clean up after the restricted-token model.
LEGACY_USER = "sbx-user"

ACCOUNT_PREFIX = "sbx-"
# Windows caps local account names at 20 characters; the prefix takes 4.
NAME_MAX = 20 - len(ACCOUNT_PREFIX)
# Marks accounts sbx created, so a leftover can be told from someone else's.
ACCOUNT_MARKER = "sbx sandbox account"
HIDE_KEY = r"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\SpecialAccounts\UserList"

_NAME_CHARS = re.compile(r"[A-Za-z0-9._-]+")
# CLI wording appended to every name-rule refusal; UIs strip it.
NAME_HINT = " — choose another with --name"


def check_sandbox_name(name: str) -> None:
    """Refuse a name the sandbox's account can't be built from (see spec,
    Sandbox names). The message names the rule and points to --name."""
    hint = NAME_HINT
    if not name:
        raise IdentityError(f"sandbox name is empty{hint}")
    if len(name) > NAME_MAX:
        raise IdentityError(
            f"sandbox name '{name}' is too long — at most {NAME_MAX} characters{hint}")
    if not _NAME_CHARS.fullmatch(name):
        raise IdentityError(
            f"sandbox name '{name}' may contain only letters, digits, '-', '_' and '.'{hint}")
    if name.startswith(".") or name.endswith("."):
        raise IdentityError(f"sandbox name '{name}' may not start or end with '.'{hint}")


def account_name(sandbox_name: str) -> str:
    return ACCOUNT_PREFIX + sandbox_name


def system_writable_dirs() -> list[Path]:
    """System directories Users (or INTERACTIVE) may create files in."""
    windir = Path(os.environ.get("SystemRoot", r"C:\Windows"))
    return [
        windir / "Temp",
        Path(os.environ.get("ProgramData", r"C:\ProgramData")),
        Path(os.environ.get("PUBLIC", r"C:\Users\Public")),
    ]


# ── credentials: one DPAPI-encrypted file, an entry per account ──

def _credentials_path() -> Path:
    return Path(os.environ.get("LOCALAPPDATA", "")) / "sbx" / "credentials.json"


def _load_credentials(path: Path) -> dict[str, str]:
    if not path.exists():
        return {}
    try:
        data = json.loads(winapi.dpapi_unprotect(path.read_bytes()).decode("utf-8"))
    except OSError as e:
        raise IdentityError(f"failed to decrypt credentials: {e}")
    # The shared-account format held one {"username", "password"} pair.
    return data if "username" not in data else {data["username"]: data["password"]}


def _save_credentials(path: Path, creds: dict[str, str]) -> None:
    if not creds:
        path.unlink(missing_ok=True)
        return
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(winapi.dpapi_protect(json.dumps(creds).encode("utf-8")))


def store_credentials(account: str, password: str, path: Path | None = None) -> None:
    path = path or _credentials_path()
    creds = _load_credentials(path)
    creds[account] = password
    _save_credentials(path, creds)


def forget_credentials(account: str, path: Path | None = None) -> None:
    path = path or _credentials_path()
    creds = _load_credentials(path)
    if creds.pop(account, None) is not None:
        _save_credentials(path, creds)


def get_credentials(account: str, path: Path | None = None) -> tuple[str, str]:
    path = path or _credentials_path()
    password = _load_credentials(path).get(account)
    if password is None:
        raise IdentityError(f"no stored credentials for {account} — re-register the sandbox")
    return account, password


# ── install-time state ──

def is_installed() -> bool:
    """`sbx install` has run: the sbx-users group exists."""
    return winapi.group_exists(SANDBOX_GROUP)


def install_group() -> str:
    """Create the sbx-users group (no-op if it exists); return its SID."""
    winapi.create_local_group(SANDBOX_GROUP, "sbx sandbox accounts")
    return winapi.account_sid(SANDBOX_GROUP)


def uninstall_group() -> None:
    winapi.delete_local_group(SANDBOX_GROUP)


def runner_paths() -> list[Path]:
    """Paths the runner (engine re-invoked as a sandbox account) must read
    and execute: the Python installation and the sbx package root."""
    import sys
    paths = {Path(sys.base_prefix).resolve(), Path(__file__).resolve().parent.parent}
    return sorted(paths)


def _set_runner_access(sid: str, grant: bool) -> None:
    sid_ptr = winapi.string_to_sid(sid)
    try:
        for path in runner_paths():
            if grant:
                winapi.grant_sid_access(
                    str(path), sid_ptr,
                    winapi.FILE_GENERIC_READ | winapi.FILE_GENERIC_EXECUTE,
                )
            else:
                winapi.remove_sid_access(str(path), sid_ptr)
    finally:
        winapi.kernel32.LocalFree(sid_ptr)


def grant_runner_access(group_sid: str) -> None:
    _set_runner_access(group_sid, grant=True)
    log.info("granted %s read+execute on %s", group_sid, runner_paths())


def revoke_runner_access(group_sid: str) -> None:
    _set_runner_access(group_sid, grant=False)


def lock_system_dirs(group_sid: str) -> None:
    """Deny sbx-users creating files directly in system_writable_dirs —
    system paths are read-only to sandboxes. Idempotent."""
    sid_ptr = winapi.string_to_sid(group_sid)
    try:
        for d in system_writable_dirs():
            winapi.remove_dir_aces(str(d), sid_ptr)
            winapi.deny_create_in_dir(str(d), sid_ptr)
    finally:
        winapi.kernel32.LocalFree(sid_ptr)


def unlock_system_dirs(group_sid: str) -> None:
    sid_ptr = winapi.string_to_sid(group_sid)
    try:
        for d in system_writable_dirs():
            winapi.remove_dir_aces(str(d), sid_ptr)
    finally:
        winapi.kernel32.LocalFree(sid_ptr)


# ── sandbox accounts ──

def _set_hidden(account: str, hidden: bool) -> None:
    """Keep the account off the sign-in screen."""
    import winreg
    if hidden:
        with winreg.CreateKey(winreg.HKEY_LOCAL_MACHINE, HIDE_KEY) as key:
            winreg.SetValueEx(key, account, 0, winreg.REG_DWORD, 0)
        return
    try:
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, HIDE_KEY, 0, winreg.KEY_SET_VALUE) as key:
            winreg.DeleteValue(key, account)
    except OSError:
        pass


def is_hidden(account: str) -> bool:
    import winreg
    try:
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, HIDE_KEY) as key:
            return winreg.QueryValueEx(key, account)[0] == 0
    except OSError:
        return False


def is_sbx_account(account: str) -> bool:
    """The account exists and carries sbx's marker."""
    return winapi.user_exists(account) and winapi.user_comment(account) == ACCOUNT_MARKER


def _first_logon(account: str, password: str) -> None:
    """Log on once so Windows creates the profile now, not at first start."""
    proc, thread, _, _ = winapi.create_process_with_logon(
        account, ".", password, "cmd.exe /c exit", winapi.CREATE_NO_WINDOW,
        cwd=os.environ.get("SystemRoot", r"C:\Windows"),
    )
    winapi.close_handle(thread)
    winapi.wait_for_process(proc, 60_000)
    winapi.close_handle(proc)


def create_sandbox_account(
    sandbox_name: str, credentials_path: Path | None = None,
) -> tuple[str, Path]:
    """Create the sandbox's account and its profile; return (account,
    profile). A leftover sbx account of that name (crashed unregister) is
    replaced; anyone else's account is refused. Requires elevation."""
    check_sandbox_name(sandbox_name)
    account = account_name(sandbox_name)
    if winapi.user_exists(account):
        if not is_sbx_account(account):
            raise IdentityError(
                f"a local account named {account} already exists and wasn't created "
                f"by sbx — choose another sandbox name with --name")
        log.warning("removing leftover sandbox account %s", account)
        delete_sandbox_account(account, credentials_path)

    password = secrets.token_urlsafe(32) + "aA1!"   # meets complexity policies
    try:
        winapi.create_user(
            account, password, comment=ACCOUNT_MARKER,
            flags=winapi.UF_DONT_EXPIRE_PASSWD | winapi.UF_PASSWD_CANT_CHANGE,
        )
        winapi.add_local_group_member(SANDBOX_GROUP, account)
        _set_hidden(account, True)
        store_credentials(account, password, credentials_path)
        _first_logon(account, password)
        profile = winapi.profile_path(winapi.account_sid(account))
        if profile is None:
            raise IdentityError(f"no profile was created for {account}")
    except BaseException:
        delete_sandbox_account(account, credentials_path)
        raise
    log.info("created sandbox account %s (profile %s)", account, profile)
    return account, profile


def delete_sandbox_account(account: str, credentials_path: Path | None = None) -> None:
    """Delete an sbx account with its profile, sign-in entry and stored
    credentials. No-op if it's missing; refuses to touch an account sbx
    didn't create. Requires elevation."""
    forget_credentials(account, credentials_path)
    _set_hidden(account, False)
    if not winapi.user_exists(account):
        return
    if not is_sbx_account(account):
        log.warning("not deleting %s: it wasn't created by sbx", account)
        return
    try:
        sid = winapi.account_sid(account)
        profile = winapi.profile_path(sid)
        # NetUserDel leaves the profile behind.
        _delete_profile(sid)
        winapi.delete_user(account)
    except OSError as e:
        raise IdentityError(f"failed to delete account {account}: {e}")
    if profile is not None:
        # DeleteProfileW leaves what's still open (WinINet's cache, for a
        # moment after logoff); it's this account's own profile, so retry.
        deadline = time.monotonic() + PROFILE_UNLOCK_S
        while profile.exists() and time.monotonic() < deadline:
            shutil.rmtree(profile, ignore_errors=True)
            if profile.exists():
                time.sleep(0.5)
        if profile.exists():
            log.warning("could not remove all of %s's profile at %s", account, profile)
    log.info("deleted sandbox account %s", account)


ERROR_SHARING_VIOLATION = 32
PROFILE_UNLOCK_S = 30   # how long Windows may keep a just-used profile locked


def _delete_profile(sid: str) -> None:
    """DeleteProfileW, retried while Windows still holds the profile (just
    after a logon ended, its hive or a file stays in use for a moment)."""
    deadline = time.monotonic() + PROFILE_UNLOCK_S
    while True:
        try:
            winapi.delete_profile(sid)
            return
        except OSError as e:
            if getattr(e, "winerror", None) != ERROR_SHARING_VIOLATION \
                    or time.monotonic() > deadline:
                raise
        time.sleep(0.5)


def leftover_accounts() -> list[str]:
    """sbx accounts on this machine (with the marker), whatever the store says."""
    return [u for u in winapi.list_users()
            if u.lower().startswith(ACCOUNT_PREFIX) and is_sbx_account(u)]


def remove_legacy_user() -> None:
    """Delete the shared pre-2026-10 account and its profile, if present."""
    if winapi.user_exists(LEGACY_USER):
        try:
            _delete_profile(winapi.account_sid(LEGACY_USER))
        except OSError as e:
            log.warning("failed to delete %s's profile: %s", LEGACY_USER, e)
        winapi.delete_user(LEGACY_USER)
