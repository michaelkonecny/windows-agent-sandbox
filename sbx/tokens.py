from __future__ import annotations

import logging

from sbx import winapi
from sbx.errors import TokenError

log = logging.getLogger(__name__)


def create_sandbox_token() -> int:
    """Strip privileges from the calling process's token.

    Called inside the runner, which already runs as the sandbox's own
    account.  DISABLE_MAX_PRIVILEGE removes every privilege except
    SeChangeNotifyPrivilege; the result is a primary token suitable for
    CreateProcessAsUser.

    No RestrictedSids.  Isolation comes from the account — mount backing
    paths are ACL'd for it, and no other sandbox's token carries it — and
    a restricted SID list is precisely what Cygwin shells cannot start
    under.  Every shell is therefore treated the same, so there is no
    per-shell branch here.
    """
    try:
        proc_token = winapi.open_process_token()
    except OSError as e:
        raise TokenError(f"failed to open process token: {e}")

    try:
        restricted = winapi.create_restricted_token(
            proc_token, winapi.DISABLE_MAX_PRIVILEGE, []
        )
    except OSError as e:
        raise TokenError(f"failed to create restricted token: {e}")
    finally:
        winapi.close_handle(proc_token)

    log.info("created privilege-stripped token")
    return restricted
