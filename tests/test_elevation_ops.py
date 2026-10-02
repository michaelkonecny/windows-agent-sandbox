"""The elevated operations' logic, with the Windows side mocked."""
from pathlib import Path

import pytest

from sbx import elevation
from sbx.errors import MountError


def test_register_sandbox_rolls_back_the_account(monkeypatch, tmp_path):
    """Test 143: mount setup fails after the account exists → the account is
    deleted again with its profile and credentials; the error propagates."""
    calls = []
    monkeypatch.setattr("sbx.identity.create_sandbox_account",
                        lambda name, creds=None: (calls.append(("create", name))
                                                  or ("sbx-" + name, tmp_path)))
    monkeypatch.setattr("sbx.identity.delete_sandbox_account",
                        lambda account, creds=None: calls.append(("delete", account)))
    monkeypatch.setattr("sbx.winapi.account_sid", lambda name: "S-1-5-21-1-2-3-1001")

    def failing_create(name, specs, workspace_root, meta_root=None):
        calls.append(("mounts", name, workspace_root))
        raise MountError("bind link failed")
    monkeypatch.setattr("sbx.mounts.create", failing_create)

    with pytest.raises(MountError):
        elevation._op_register_sandbox(
            sandbox_name="proj", specs=[{"source": str(tmp_path), "target": "repo"}])
    assert calls == [("create", "proj"), ("mounts", "proj", tmp_path), ("delete", "sbx-proj")]


def test_register_sandbox_returns_account_and_profile(monkeypatch, tmp_path):
    monkeypatch.setattr("sbx.identity.create_sandbox_account",
                        lambda name, creds=None: ("sbx-" + name, tmp_path))
    monkeypatch.setattr("sbx.winapi.account_sid", lambda name: "S-1-5-21-1-2-3-1001")
    created = []
    monkeypatch.setattr("sbx.mounts.create",
                        lambda name, specs, workspace_root, meta_root=None: created.append(specs))
    result = elevation._op_register_sandbox(
        sandbox_name="proj", specs=[{"source": "C:/src", "target": "repo"}])
    assert result == {"account": "sbx-proj", "profile_path": str(tmp_path)}
    (spec,) = created[0]
    assert (spec.source, spec.target, spec.account_sid) == (Path("C:/src"), "repo", "S-1-5-21-1-2-3-1001")


def test_unregister_sandbox_skips_account_for_legacy(monkeypatch, tmp_path):
    """A shared-account sandbox has no account of its own to delete."""
    calls = []
    monkeypatch.setattr("sbx.mounts.destroy",
                        lambda name, workspace_root, meta_root=None: calls.append(("destroy", name)))
    monkeypatch.setattr("sbx.identity.delete_sandbox_account",
                        lambda account, creds=None: calls.append(("delete", account)))
    elevation._op_unregister_sandbox(sandbox_name="old", account="", workspace_root=str(tmp_path))
    elevation._op_unregister_sandbox(sandbox_name="new", account="sbx-new", workspace_root=str(tmp_path))
    assert calls == [("destroy", "old"), ("destroy", "new"), ("delete", "sbx-new")]


def test_register_sandbox_takes_down_leftover_mounts(monkeypatch, tmp_path):
    """Test 141 (unit side): a leftover account's bind links (in its old
    profile) are destroyed before the account is replaced."""
    calls = []
    old_profile = tmp_path / "old"
    monkeypatch.setattr("sbx.identity.is_sbx_account", lambda account: account == "sbx-proj")
    monkeypatch.setattr("sbx.winapi.account_sid", lambda name: "S-1-5-21-1-2-3-1001")
    monkeypatch.setattr("sbx.winapi.profile_path", lambda sid: old_profile)
    monkeypatch.setattr("sbx.mounts.destroy",
                        lambda name, workspace_root, meta_root=None: calls.append(("destroy", workspace_root)))
    monkeypatch.setattr("sbx.identity.create_sandbox_account",
                        lambda name, creds=None: calls.append(("create", name)) or ("sbx-proj", tmp_path / "new"))
    monkeypatch.setattr("sbx.mounts.create",
                        lambda name, specs, workspace_root, meta_root=None: calls.append(("mounts", workspace_root)))
    elevation._op_register_sandbox(sandbox_name="proj", specs=[])
    assert calls == [("destroy", old_profile), ("create", "proj"), ("mounts", tmp_path / "new")]
