from __future__ import annotations

import json
import logging
import os
import re
import secrets
import time
from pathlib import Path

from sbx import winapi
from sbx.errors import IdentityError

log = logging.getLogger(__name__)

# Every sandbox account is this prefix plus the sandbox name.
ACCOUNT_PREFIX = "sbx-"

# Where Windows keeps local profiles, and so where a sandbox lives.
USERS_ROOT = Path("C:/Users")

# Twelve keeps the account name at 16, inside the 20 characters a Windows
# account name allows. The remaining four are slack, not reserved: a
# collision suffix is applied within the 12 by shortening the base.
MAX_NAME_LENGTH = 12

# What a name may contain, which is exactly what sanitising can produce.
# Derivation and validation therefore agree: anything derivation would
# have rewritten is refused when the user types it instead.
_LEGAL = re.compile(r"[a-z0-9-]")


def account_name(name: str) -> str:
    """The local account a sandbox of this name runs as."""
    return f"{ACCOUNT_PREFIX}{name}"


def account_home(name: str) -> Path:
    """A sandbox's home directory: its profile, and where its mount
    targets appear, so the shell reaches a mount as ~/<target>."""
    return USERS_ROOT / account_name(name)


def _sanitise(raw: str) -> str:
    """A legal name derived from arbitrary text, or "" if nothing survives.

    Lowercase, every other character replaced with `-`, runs collapsed,
    separators stripped from both ends. Truncation is plain rather than at
    a segment boundary: `windows-agent-sandbox` gives `windows-agen`, which
    is ugly but distinctive, where stopping at a boundary would give the
    generic and misleading `windows`.
    """
    cleaned = "".join(
        c if _LEGAL.fullmatch(c) else "-" for c in raw.lower()
    )
    cleaned = re.sub(r"-+", "-", cleaned).strip("-")
    # Stripped again after truncating: a cut that lands on a separator
    # would otherwise leave the name ending in one.
    return cleaned[:MAX_NAME_LENGTH].rstrip("-")


def _validate(name: str) -> str:
    """A name the user typed, lowercased and checked, or a refusal.

    Lowercasing is not a change of identity — Windows account names are
    case-insensitive, so `Alpha` and `alpha` are the same account. Anything
    else is refused rather than rewritten: the name becomes an account the
    user will see in `net user`, so silently altering it is worse than
    saying no.
    """
    name = name.lower()
    if not name:
        raise IdentityError("sandbox name is empty")
    if len(name) > MAX_NAME_LENGTH:
        raise IdentityError(
            f"sandbox name '{name}' is longer than {MAX_NAME_LENGTH} "
            f"characters"
        )
    for c in name:
        if not _LEGAL.fullmatch(c):
            raise IdentityError(
                f"sandbox name '{name}' contains '{c}', which is not "
                f"allowed; use letters, digits and '-'"
            )
    return name


def sandbox_name(project_path: Path | str, requested: str | None = None) -> str:
    """The name a sandbox will carry, derived or validated.

    With `requested`, validates what the user gave. Without it, derives one
    from the project directory. Collisions are the engine's to resolve —
    see Sandbox name in the project spec.
    """
    if requested is not None:
        return _validate(requested)

    derived = _sanitise(Path(project_path).name)
    if not derived:
        raise IdentityError(
            f"cannot derive a sandbox name from {project_path}; "
            f"pass --name"
        )
    return derived


def suffixed_name(base: str, n: int) -> str:
    """`base` with `n` appended, shortened so the result still fits.

    Offered as a prefilled suggestion when a name collides, so it has to
    be a name the user could have typed themselves.
    """
    suffix = str(n)
    return base[:MAX_NAME_LENGTH - len(suffix)] + suffix


SANDBOX_GROUP = "sbx-sandboxes"

# A throwaway logon should take well under a second — 0.4s measured — so
# a long wait here means something is wrong rather than slow.
PROFILE_LOGON_TIMEOUT_MS = 60_000

# How long to wait for Windows to unload a profile hive after the
# account's last process exits, before the profile can be deleted.
PROFILE_UNLOAD_TIMEOUT = 30.0


def _credentials_path(name: str, path: Path | None = None) -> Path:
    """Where one sandbox's credentials live.

    One file per sandbox rather than a shared registry, so destroy deletes
    a file instead of rewriting something other sandboxes are reading.
    """
    if path is not None:
        return path
    return (
        Path(os.environ.get("LOCALAPPDATA", ""))
        / "sbx" / "credentials" / f"{name}.bin"
    )


def store_credentials(
    name: str, account: str, password: str, path: Path | None = None
) -> None:
    """DPAPI-encrypt a sandbox's credentials, scoped to the host user."""
    creds = json.dumps(
        {"username": account, "password": password}
    ).encode("utf-8")
    creds_path = _credentials_path(name, path)
    creds_path.parent.mkdir(parents=True, exist_ok=True)
    creds_path.write_bytes(winapi.dpapi_protect(creds))


def get_credentials(name: str, path: Path | None = None) -> tuple[str, str]:
    """(account, password) for one sandbox, from the DPAPI store."""
    creds_path = _credentials_path(name, path)
    if not creds_path.exists():
        raise IdentityError(f"credentials not found at {creds_path}")
    try:
        decrypted = winapi.dpapi_unprotect(creds_path.read_bytes())
    except OSError as e:
        raise IdentityError(f"failed to decrypt credentials: {e}")
    data = json.loads(decrypted.decode("utf-8"))
    return data["username"], data["password"]


def create_sandbox_group() -> None:
    """Create the group every sandbox account joins.

    Exists so the WFP rules have one SID to scope to, rather than being
    rewritten whenever a sandbox appears or goes away.  Install-time and
    idempotent.  Requires elevation.
    """
    try:
        created = winapi.create_local_group(
            SANDBOX_GROUP, "sbx sandbox accounts"
        )
    except OSError as e:
        raise IdentityError(f"failed to create group {SANDBOX_GROUP}: {e}")
    log.info(
        "created group %s" if created else "group %s already exists",
        SANDBOX_GROUP,
    )


def delete_sandbox_group() -> None:
    try:
        winapi.delete_local_group(SANDBOX_GROUP)
    except OSError as e:
        raise IdentityError(f"failed to delete group {SANDBOX_GROUP}: {e}")


def sandbox_group_sid() -> str:
    """The sandbox group's SID, which the WFP rules are scoped to."""
    try:
        return winapi.lookup_account_sid(SANDBOX_GROUP)
    except OSError as e:
        raise IdentityError(f"group {SANDBOX_GROUP} not found: {e}")


def _materialise_profile(account: str, password: str) -> None:
    r"""Log the account on once so Windows creates its profile.

    Load-bearing ordering rather than tidiness.  Mount directories are
    made under C:\Users\<account>, and if a directory is already sitting
    there at first logon Windows puts the real profile at
    <account>.<COMPUTERNAME> instead — measured — which leaves ~ pointing
    somewhere with no mounts in it.  So this runs before any mount
    directory exists.  Costs about 0.4s.
    """
    try:
        proc, thread, _pid, _ = winapi.create_process_with_logon(
            account, ".", password, "cmd.exe /c exit",
            creation_flags=winapi.CREATE_NO_WINDOW,
        )
    except OSError as e:
        raise IdentityError(f"failed to log {account} on: {e}")

    winapi.close_handle(thread)
    try:
        winapi.wait_for_process(proc, timeout_ms=PROFILE_LOGON_TIMEOUT_MS)
    finally:
        winapi.close_handle(proc)


def create_account(name: str) -> str:
    """Create a sandbox's account, ready for its mounts to be laid down.

    Creates sbx-<name>, joins it to the sandbox group, hides it from the
    sign-in screen, logs it on once so Windows makes its profile, and
    stores DPAPI-encrypted credentials.  Returns the account name.
    Requires elevation.
    """
    account = account_name(name)

    # Reclaiming a leftover is the caller's job, not this one's: its bind
    # links may still be mapped into the profile, and deleting the profile
    # would follow them into the backing files. The engine takes the
    # mounts away first. See Engine.create.
    if winapi.user_exists(account):
        raise IdentityError(
            f"account {account} already exists; remove its mounts and the "
            f"account before creating a sandbox of that name"
        )

    password = secrets.token_urlsafe(32)
    try:
        winapi.create_user(account, password)
    except OSError as e:
        raise IdentityError(f"failed to create account {account}: {e}")

    try:
        store_credentials(name, account, password)
        winapi.add_group_member(SANDBOX_GROUP, account)
        winapi.hide_account_from_signin(account)
        _materialise_profile(account, password)
    except (OSError, IdentityError):
        # No half-built account survives: whatever got as far as existing
        # goes back out, so the next create starts from nothing.
        delete_account(name)
        raise

    log.info("created account %s", account)
    return account


def _delete_profile_when_unloaded(account: str, sid: str) -> None:
    r"""Remove the profile, waiting for Windows to let go of its hive.

    A logon leaves the profile hive loaded for a short while after the
    process exits, and DeleteProfileW fails with a sharing violation until
    it unloads.  Worth waiting out rather than warning past: a profile
    directory left at C:\Users\<account> makes the next logon for that
    name divert to <account>.<COMPUTERNAME>, which is silent and takes the
    mounts with it.
    """
    deadline = time.monotonic() + PROFILE_UNLOAD_TIMEOUT
    while True:
        try:
            winapi.delete_profile(sid)
            return
        except OSError as e:
            if e.winerror != winapi.ERROR_SHARING_VIOLATION:
                log.warning(
                    "could not delete the profile of %s: %s", account, e
                )
                return
            if time.monotonic() >= deadline:
                raise IdentityError(
                    f"the profile of {account} is still in use after "
                    f"{PROFILE_UNLOAD_TIMEOUT:.0f}s; deleting it later is "
                    f"required before a sandbox of that name is recreated"
                )
            time.sleep(0.5)


def delete_account(name: str) -> None:
    """Delete a sandbox's account, profile, registry entry and credentials.

    Tolerant of each part already being gone — a destroy that died midway
    leaves some of the four behind, and teardown has to finish from
    whatever state it finds.  Requires elevation.

    The caller takes the mounts away first.  DeleteProfileW deletes the
    profile directory recursively, and a bind link still mapped inside it
    would send that delete straight into the backing files.
    """
    account = account_name(name)

    # Resolved while the account still exists: DeleteProfileW takes the
    # SID, and removes the profile directory and its registry entry
    # together.
    try:
        sid = winapi.lookup_account_sid(account)
    except OSError:
        sid = None

    if sid:
        _delete_profile_when_unloaded(account, sid)

    try:
        winapi.delete_user(account)
    except OSError as e:
        raise IdentityError(f"failed to delete account {account}: {e}")

    winapi.unhide_account_from_signin(account)
    _credentials_path(name).unlink(missing_ok=True)
    log.info("removed account %s", account)


def account_exists(name: str) -> bool:
    """Whether a sandbox of this name already has an account."""
    return winapi.user_exists(account_name(name))


def leftover_sandbox_names() -> list[str]:
    """Sandbox names that still have an account on the machine.

    Uninstall walks these: a destroy that died midway leaves an account
    behind and nothing else knows to look for it, since the store record
    is gone.
    """
    return [
        account[len(ACCOUNT_PREFIX):]
        for account in winapi.list_users()
        if account.lower().startswith(ACCOUNT_PREFIX)
    ]


def sweep_leftover_profiles() -> list[str]:
    r"""Remove sbx profiles whose account has already gone.

    Read from Windows' own ProfileList rather than from the accounts, so a
    diverted C:\Users\sbx-<name>.<COMPUTERNAME> is found too.  Returns
    what it removed, for the caller to report.

    Callers must have taken the mounts away first: DeleteProfileW deletes
    the profile directory recursively, and a bind link still mapped inside
    it would send that delete into the backing files.
    """
    removed: list[str] = []
    for sid, path in winapi.list_profiles():
        if not Path(path).name.lower().startswith(ACCOUNT_PREFIX):
            continue
        try:
            if winapi.delete_profile(sid):
                removed.append(path)
        except OSError as e:
            log.warning("could not remove leftover profile %s: %s", path, e)
    return removed
