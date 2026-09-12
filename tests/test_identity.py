"""Per-sandbox accounts: creation, deletion and credential storage.

The lifecycle tests create real local accounts, so every one of them
tears down in `finally`.  A leftover shows up in `net user` as
`sbx-<name>`; `sbx uninstall` sweeps them.
"""

from __future__ import annotations

import os
import uuid
from pathlib import Path

import pytest

from sbx import identity, winapi
from sbx.errors import IdentityError


@pytest.fixture
def name():
    """A name no other sandbox or test run can be using."""
    return f"t{uuid.uuid4().hex[:7]}"


def profile_dir(name: str) -> Path:
    return Path(r"C:\Users") / identity.account_name(name)


def diverted_profile_dir(name: str) -> Path:
    """Where Windows puts the profile when a directory is already sitting
    at the unsuffixed path — the failure this ordering exists to avoid."""
    return Path(
        rf"C:\Users\{identity.account_name(name)}."
        f"{os.environ['COMPUTERNAME']}"
    )


# ── Credentials ──────────────────────────────────────────────


def test_credentials_round_trip(tmp_path):
    identity.store_credentials(
        "alpha", "sbx-alpha", "s3cret-p@ss!", tmp_path / "alpha.bin"
    )
    account, password = identity.get_credentials(
        "alpha", tmp_path / "alpha.bin"
    )
    assert account == "sbx-alpha"
    assert password == "s3cret-p@ss!"


def test_each_sandbox_has_its_own_credential_file(tmp_path, monkeypatch):
    """One file per sandbox, so destroy deletes a file rather than
    rewriting a shared one."""
    monkeypatch.setenv("LOCALAPPDATA", str(tmp_path))

    identity.store_credentials("alpha", "sbx-alpha", "pw-alpha")
    identity.store_credentials("beta", "sbx-beta", "pw-beta")

    assert identity.get_credentials("alpha") == ("sbx-alpha", "pw-alpha")
    assert identity.get_credentials("beta") == ("sbx-beta", "pw-beta")
    assert identity._credentials_path("alpha").name == "alpha.bin"


def test_missing_credentials_say_which_file(tmp_path):
    with pytest.raises(IdentityError, match="absent.bin"):
        identity.get_credentials("absent", tmp_path / "absent.bin")


# ── Account lifecycle ────────────────────────────────────────


@pytest.mark.elevation
def test_the_sandbox_group_is_created_idempotently():
    identity.create_sandbox_group()
    identity.create_sandbox_group()
    assert winapi.local_group_exists(identity.SANDBOX_GROUP)


@pytest.mark.elevation
def test_a_created_account_is_grouped_hidden_and_has_a_profile(name):
    identity.create_sandbox_group()
    account = identity.create_account(name)
    try:
        assert account == identity.account_name(name)
        assert winapi.user_exists(account)

        members = [m.lower() for m in
                   winapi.local_group_members(identity.SANDBOX_GROUP)]
        assert any(m.endswith(account.lower()) for m in members), members

        assert winapi.account_is_hidden(account)

        # The unsuffixed path, not sbx-<name>.<COMPUTERNAME>: the suffixed
        # form means a directory existed before the first logon, and the
        # mounts would then be created somewhere `~` never points at.
        assert profile_dir(name).exists()
        assert not diverted_profile_dir(name).exists()
    finally:
        identity.delete_account(name)


@pytest.mark.elevation
def test_delete_takes_the_account_profile_registry_entry_and_credentials(name):
    identity.create_sandbox_group()
    account = identity.create_account(name)
    assert identity._credentials_path(name).exists()

    identity.delete_account(name)

    assert not winapi.user_exists(account)
    assert not profile_dir(name).exists()
    assert not winapi.account_is_hidden(account)
    assert not identity._credentials_path(name).exists()


@pytest.mark.elevation
def test_delete_tolerates_everything_already_being_gone(name):
    """A destroy that died midway leaves some of the four behind, so
    deleting has to finish from whatever state it finds."""
    identity.delete_account(name)
    identity.delete_account(name)


@pytest.mark.elevation
def test_a_leftover_account_is_replaced_rather_than_reused(name):
    """The spec's edge case: a stale account must not carry old group
    membership or ACLs into a new sandbox."""
    identity.create_sandbox_group()
    identity.create_account(name)
    try:
        first = identity.get_credentials(name)
        identity.create_account(name)
        second = identity.get_credentials(name)
        assert first[1] != second[1], "the account was reused, not recreated"
        assert profile_dir(name).exists()
    finally:
        identity.delete_account(name)
