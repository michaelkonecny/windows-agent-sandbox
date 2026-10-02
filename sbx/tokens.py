from __future__ import annotations

import logging

from sbx import winapi
from sbx.errors import TokenError

log = logging.getLogger(__name__)

# OWNER RIGHTS with no access: drops the owner's implicit right to read and
# rewrite the DACL.
NO_OWNER_RIGHTS = "(A;;0x0;;;OW)"


def own_access_sddl(account_sid: str) -> str:
    """ACEs granting full access to SYSTEM and this sandbox's account only."""
    return f"(A;;GA;;;SY)(A;;GA;;;{account_sid})"


def process_sddl(account_sid: str) -> str:
    """SD for a sandbox shell process: own access, plus query/synchronize
    for Everyone so the host can inspect and wait on it."""
    return f"D:{own_access_sddl(account_sid)}(A;;0x101000;;;WD)"


def runner_lock_sddl(host_sid: str) -> str:
    """The runner's (and its conhost's) objects: SYSTEM and the host user.
    The shell runs as the same account and would own these objects; OWNER
    RIGHTS takes the owner's implicit rights away."""
    return f"D:(A;;GA;;;SY)(A;;GA;;;{host_sid}){NO_OWNER_RIGHTS}"


def create_sandbox_token() -> int:
    """Create the token a sandbox shell runs under: the runner's own account
    with all privileges stripped except SeChangeNotifyPrivilege
    (DISABLE_MAX_PRIVILEGE), and no RestrictedSids — Schannel refuses any
    restricted token (see spec, Why one account per sandbox). Must be called
    by the runner, i.e. inside the sandbox account's logon session."""
    try:
        proc_token = winapi.open_process_token()
    except OSError as e:
        raise TokenError(f"failed to open process token: {e}")
    try:
        account_sid = winapi.token_user_sid(proc_token)
        token = winapi.create_restricted_token(proc_token, winapi.DISABLE_MAX_PRIVILEGE, [])
    except OSError as e:
        raise TokenError(f"failed to create sandbox token: {e}")
    finally:
        winapi.close_handle(proc_token)

    try:
        own = own_access_sddl(account_sid)
        # Everyone may query the token (the host verifies owner/elevation).
        winapi.set_kernel_object_dacl(token, f"D:{own}(A;;0x8;;;WD)")
        # Processes the shell starts get the shell's own DACL: full access for
        # this sandbox, query/synchronize for everyone — the proxy (host user)
        # must open a connecting child to find its Job Object.
        winapi.set_token_default_dacl(token, process_sddl(account_sid))
    except OSError as e:
        winapi.close_handle(token)
        raise TokenError(f"failed to set token DACLs: {e}")

    log.info("created sandbox token for %s", account_sid)
    return token
