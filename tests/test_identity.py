import pytest

from sbx import identity, winapi
from sbx.errors import SandboxError


@pytest.mark.parametrize("name", ["a", "my-project", "my_proj.v2", "A1b2C3d4E5f6G7h8"])
def test_sandbox_name_accepted(name):
    """Test 142: up to 16 letters, digits, '-', '_', inner '.'."""
    identity.check_sandbox_name(name)


@pytest.mark.parametrize("name, rule", [
    ("a" * 17, "16 characters"),
    ("", "empty"),
    (".hidden", "start or end with"),
    ("trailing.", "start or end with"),
    ("has space", "letters, digits"),
    *[(f"x{c}y", "letters, digits") for c in '"/\\[]:;|=,+*?<>@'],
])
def test_sandbox_name_refused(name, rule):
    """Test 142: each refusal names the rule and points to --name."""
    with pytest.raises(SandboxError) as info:
        identity.check_sandbox_name(name)
    assert rule in str(info.value)
    assert "--name" in str(info.value)


def test_account_name():
    assert identity.account_name("my-project") == "sbx-my-project"
    assert len(identity.account_name("a" * identity.NAME_MAX)) == 20


def test_dpapi_roundtrip_per_account(tmp_path):
    """Test 21: credentials of two accounts stored and read independently."""
    creds = tmp_path / "creds.json"
    identity.store_credentials("sbx-a", "pw-a", creds)
    identity.store_credentials("sbx-b", "pw-b", creds)
    assert identity.get_credentials("sbx-a", creds) == ("sbx-a", "pw-a")
    assert identity.get_credentials("sbx-b", creds) == ("sbx-b", "pw-b")
    identity.forget_credentials("sbx-a", creds)
    with pytest.raises(SandboxError):
        identity.get_credentials("sbx-a", creds)
    assert identity.get_credentials("sbx-b", creds) == ("sbx-b", "pw-b")


def test_is_installed(monkeypatch):
    """Test 125: installed means the sbx-users group exists."""
    monkeypatch.setattr(winapi, "group_exists", lambda name: name == identity.SANDBOX_GROUP)
    assert identity.is_installed()
    monkeypatch.setattr(winapi, "group_exists", lambda name: False)
    assert not identity.is_installed()


@pytest.fixture
def group():
    winapi.create_local_group(identity.SANDBOX_GROUP, "sbx sandbox accounts")
    return identity.SANDBOX_GROUP


@pytest.mark.elevation
@pytest.mark.integration
def test_create_and_delete_sandbox_account(group, tmp_path):
    """Tests 22, 23: account in the group, never-expiring password the account
    can't change, hidden, marked, with a profile; deletion removes it all."""
    creds = tmp_path / "creds.json"
    account = identity.account_name("itest-acct")
    identity.delete_sandbox_account(account, creds)
    try:
        name, profile = identity.create_sandbox_account("itest-acct", creds)
        assert name == account
        assert winapi.user_exists(account)
        assert account.lower() in [m.lower() for m in winapi.local_group_members(group)]
        flags = winapi.user_flags(account)
        assert flags & winapi.UF_DONT_EXPIRE_PASSWD and flags & winapi.UF_PASSWD_CANT_CHANGE
        assert winapi.user_comment(account) == identity.ACCOUNT_MARKER
        assert identity.is_hidden(account)
        assert profile.is_dir()
        assert identity.get_credentials(account, creds)[0] == account
        sid = winapi.account_sid(account)
    finally:
        identity.delete_sandbox_account(account, creds)
    assert not winapi.user_exists(account)
    assert not profile.exists()
    assert winapi.profile_path(sid) is None
    assert not identity.is_hidden(account)
    with pytest.raises(SandboxError):
        identity.get_credentials(account, creds)
    identity.delete_sandbox_account(account, creds)   # missing → no-op


@pytest.mark.elevation
@pytest.mark.integration
def test_profile_deleted_right_after_use(group, tmp_path):
    """Test 23: the profile goes even when the account ran something moments
    before — Windows keeps it locked briefly after a logon ends."""
    import os
    creds = tmp_path / "creds.json"
    account = identity.account_name("itest-used")
    identity.delete_sandbox_account(account, creds)
    _, profile = identity.create_sandbox_account("itest-used", creds)
    _, password = identity.get_credentials(account, creds)
    bash = r"C:\Program Files\Git\bin\bash.exe"
    commands = ["cmd.exe /c echo hi > %TEMP%\\x.txt"]
    if os.path.isfile(bash):
        commands.append(f'"{bash}" -c "echo hi > ~/x.txt"')
    for cmd in commands:
        proc, thread, _, _ = winapi.create_process_with_logon(
            account, ".", password, cmd, winapi.CREATE_NO_WINDOW, cwd=r"C:\Windows")
        winapi.close_handle(thread)
        winapi.wait_for_process(proc, 30_000)
        winapi.close_handle(proc)
    identity.delete_sandbox_account(account, creds)
    assert not winapi.user_exists(account)
    assert not profile.exists(), f"{profile} left behind"


@pytest.mark.elevation
@pytest.mark.integration
def test_leftover_and_foreign_accounts(group, tmp_path):
    """Test 141 (unit side): a marked leftover is replaced; an unmarked
    account of the same name is refused and left untouched."""
    creds = tmp_path / "creds.json"
    account = identity.account_name("itest-left")
    identity.delete_sandbox_account(account, creds)
    try:
        identity.create_sandbox_account("itest-left", creds)
        old_sid = winapi.account_sid(account)
        identity.create_sandbox_account("itest-left", creds)   # leftover: replaced
        assert winapi.account_sid(account) != old_sid
        identity.delete_sandbox_account(account, creds)

        assert winapi.create_user(account, "Foreign-pw-123!", comment="someone else's")
        with pytest.raises(SandboxError, match=account):
            identity.create_sandbox_account("itest-left", creds)
        assert winapi.user_comment(account) == "someone else's"
    finally:
        winapi.delete_user(account)
