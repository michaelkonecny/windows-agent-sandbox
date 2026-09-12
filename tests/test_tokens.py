"""The token the sandbox shell runs under.

Asserted against the handle rather than from inside a sandbox: `whoami
/priv` needs one of the privileges DISABLE_MAX_PRIVILEGE strips, so the
shell cannot report on its own token.
"""

import pytest

from sbx import winapi
from sbx.tokens import create_sandbox_token


@pytest.mark.integration
def test_privileges_are_stripped():
    """DISABLE_MAX_PRIVILEGE leaves at most SeChangeNotifyPrivilege."""
    token = create_sandbox_token()
    try:
        assert winapi.get_token_enabled_privilege_count(token) <= 1
    finally:
        winapi.close_handle(token)


@pytest.mark.integration
def test_the_token_carries_no_restricted_sids():
    """A restricted SID list is what Cygwin shells cannot start under, and
    isolation no longer needs one — it comes from the sandbox's account.
    """
    token = create_sandbox_token()
    try:
        assert winapi.get_token_restricted_sids(token) == []
    finally:
        winapi.close_handle(token)


@pytest.mark.integration
def test_every_shell_gets_the_same_token():
    """No per-shell variant: the Cygwin carve-out that cost git-bash its
    isolation is gone, so two calls must be indistinguishable."""
    first = create_sandbox_token()
    second = create_sandbox_token()
    try:
        assert (
            winapi.get_token_restricted_sids(first)
            == winapi.get_token_restricted_sids(second)
        )
        assert (
            winapi.get_token_enabled_privilege_count(first)
            == winapi.get_token_enabled_privilege_count(second)
        )
    finally:
        winapi.close_handle(first)
        winapi.close_handle(second)
