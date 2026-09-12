"""Bind links and the one ACE that isolates a sandbox's mounts.

The account is real: `mounts.create` resolves it by name, and what the
ACE buys is only meaningful against an account that exists.  One account
serves the whole module, since creating one costs a logon.
"""

from __future__ import annotations

import uuid

import pytest

from sbx import identity, winapi
from sbx.mounts import MountSpec, create, destroy, verify

SANDBOX = "test-sbx"


@pytest.fixture(scope="module")
def account():
    if not winapi.is_elevated():
        pytest.skip("creating an account needs admin privileges")
    name = f"m{uuid.uuid4().hex[:7]}"
    identity.create_sandbox_group()
    created = identity.create_account(name)
    try:
        yield created
    finally:
        identity.delete_account(name)


@pytest.fixture
def account_sid(account):
    return winapi.lookup_account_sid(account)


@pytest.fixture
def roots(tmp_path):
    r"""A home to hang mounts off, and somewhere for the metadata.

    The home stands in for C:\Users\sbx-<name>; `create` needs it to exist
    already, exactly as the real profile does.
    """
    home_root = tmp_path / "users"
    (home_root / identity.account_name(SANDBOX)).mkdir(parents=True)
    return home_root, tmp_path / "meta"


@pytest.mark.elevation
def test_create_bind_links(tmp_path, account, roots):
    home_root, meta = roots
    source = tmp_path / "backing"
    source.mkdir()
    (source / "data.txt").write_text("content")

    specs = [MountSpec(source=source, target="repo", account=account)]
    create(SANDBOX, specs, home_root=home_root, meta_root=meta)
    try:
        target = home_root / identity.account_name(SANDBOX) / "repo"
        assert target.exists()
        assert (target / "data.txt").read_text() == "content"
        assert verify(SANDBOX, home_root=home_root, meta_root=meta) == []
    finally:
        destroy(SANDBOX, home_root=home_root, meta_root=meta)


@pytest.mark.elevation
def test_targets_sit_directly_in_the_sandbox_home(tmp_path, account, roots):
    """No per-sandbox subdirectory: the account is already per-sandbox, so
    the shell reaches a mount as ~/<target>."""
    home_root, meta = roots
    source = tmp_path / "backing"
    source.mkdir()

    create(SANDBOX, [MountSpec(source=source, target="repo", account=account)],
           home_root=home_root, meta_root=meta)
    try:
        home = home_root / identity.account_name(SANDBOX)
        assert (home / "repo").exists()
        assert not (home / SANDBOX).exists()
    finally:
        destroy(SANDBOX, home_root=home_root, meta_root=meta)


@pytest.mark.elevation
def test_one_ace_is_added_and_taken_away_again(
    tmp_path, account, account_sid, roots
):
    """The account's ACE is the isolation, and it is the sandbox's own, so
    destroy revokes it outright — nothing is shared, so nothing has to be
    reference-counted."""
    home_root, meta = roots
    source = tmp_path / "backing"
    source.mkdir()

    before = winapi.path_dacl_sids(str(source))
    create(SANDBOX, [MountSpec(source=source, target="code", account=account)],
           home_root=home_root, meta_root=meta)
    granted = winapi.path_dacl_sids(str(source))
    assert granted.count(account_sid) == 1, granted

    destroy(SANDBOX, home_root=home_root, meta_root=meta)
    assert winapi.path_dacl_sids(str(source)) == before


@pytest.mark.elevation
def test_two_sandboxes_may_mount_the_same_directory(
    tmp_path, account, account_sid, roots
):
    """Each sandbox gets its own ACE for its own account, so destroying one
    cannot cost the other access to a shared backing path."""
    home_root, meta = roots
    other_name = f"m{uuid.uuid4().hex[:7]}"
    other = identity.create_account(other_name)
    other_sid = winapi.lookup_account_sid(other)
    (home_root / identity.account_name("other-sbx")).mkdir(parents=True)

    source = tmp_path / "shared"
    source.mkdir()
    (source / "data.txt").write_text("shared content")

    try:
        create(SANDBOX,
               [MountSpec(source=source, target="repo", account=account)],
               home_root=home_root, meta_root=meta)
        create("other-sbx",
               [MountSpec(source=source, target="repo", account=other)],
               home_root=home_root, meta_root=meta)

        destroy(SANDBOX, home_root=home_root, meta_root=meta)

        sids = winapi.path_dacl_sids(str(source))
        assert other_sid in sids, "destroying one sandbox revoked the other's"
        assert account_sid not in sids
    finally:
        destroy("other-sbx", home_root=home_root, meta_root=meta)
        identity.delete_account(other_name)


@pytest.mark.elevation
def test_destroy_removes_bind_links(tmp_path, account, roots):
    home_root, meta = roots
    source = tmp_path / "backing"
    source.mkdir()

    create(SANDBOX, [MountSpec(source=source, target="repo", account=account)],
           home_root=home_root, meta_root=meta)
    target = home_root / identity.account_name(SANDBOX) / "repo"
    assert target.exists()

    destroy(SANDBOX, home_root=home_root, meta_root=meta)
    assert not target.exists()


@pytest.mark.elevation
def test_destroy_leaves_the_home_itself_alone(tmp_path, account, roots):
    """The home is the account's profile; DeleteProfileW owns it, and a
    recursive delete here would reach through a live bind link."""
    home_root, meta = roots
    source = tmp_path / "backing"
    source.mkdir()

    create(SANDBOX, [MountSpec(source=source, target="repo", account=account)],
           home_root=home_root, meta_root=meta)
    destroy(SANDBOX, home_root=home_root, meta_root=meta)

    assert (home_root / identity.account_name(SANDBOX)).exists()


@pytest.mark.elevation
def test_leftover_cleanup(tmp_path, account, roots):
    home_root, meta = roots
    source = tmp_path / "backing"
    source.mkdir()
    (source / "data.txt").write_text("content")

    target = home_root / identity.account_name(SANDBOX) / "repo"
    target.mkdir(parents=True)
    winapi.create_bind_link(str(target), str(source))

    create(SANDBOX, [MountSpec(source=source, target="repo", account=account)],
           home_root=home_root, meta_root=meta)
    try:
        assert (target / "data.txt").read_text() == "content"
    finally:
        destroy(SANDBOX, home_root=home_root, meta_root=meta)


@pytest.mark.elevation
def test_file_mount(tmp_path, account, roots):
    """The config example mounts a single file, not a directory.

    create makes every virtual path a directory before mapping it, which
    reads as though a file source would break — the bind filter maps the
    file over it regardless and the target reads back as the file.
    """
    home_root, meta = roots
    backing = tmp_path / "backing"
    backing.mkdir()
    source = backing / "some-tool.json"
    source.write_text('{"hello": "from host"}', encoding="utf-8")

    specs = [
        MountSpec(
            source=source, target="config/some-tool.json", account=account
        )
    ]
    create(SANDBOX, specs, home_root=home_root, meta_root=meta)
    try:
        target = (
            home_root / identity.account_name(SANDBOX)
            / "config" / "some-tool.json"
        )
        assert target.read_text(encoding="utf-8") == '{"hello": "from host"}'
    finally:
        destroy(SANDBOX, home_root=home_root, meta_root=meta)
