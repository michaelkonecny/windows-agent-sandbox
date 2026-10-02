import pytest

from sbx import winapi
from sbx.tokens import create_sandbox_token, runner_lock_sddl


@pytest.mark.integration
def test_sandbox_token_has_no_restricted_sids():
    """Test 29: no RestrictedSids; the token is the caller's own account."""
    token = create_sandbox_token()
    try:
        assert winapi.get_token_restricted_sids(token) == []
        own = winapi.open_process_token(winapi.TOKEN_QUERY)
        try:
            assert winapi.token_user_sid(token) == winapi.token_user_sid(own)
        finally:
            winapi.close_handle(own)
    finally:
        winapi.close_handle(token)


@pytest.mark.integration
def test_no_dangerous_privileges():
    """Test 32: DISABLE_MAX_PRIVILEGE leaves at most SeChangeNotifyPrivilege."""
    token = create_sandbox_token()
    try:
        assert winapi.get_token_enabled_privilege_count(token) <= 1
    finally:
        winapi.close_handle(token)


def test_runner_lock_sddl_parses_and_drops_owner_rights():
    """The lock names SYSTEM, the host user, and OWNER RIGHTS with no access."""
    sddl = runner_lock_sddl("S-1-5-21-1-2-3-1001")
    assert "(A;;0x0;;;OW)" in sddl
    sd = winapi.SecurityDescriptor(sddl)   # Windows accepts it
    sd.close()
