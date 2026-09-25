import pytest
from pathlib import Path

from sbx import winapi
from sbx.identity import generate_sid
from sbx.mounts import MountSpec, create, destroy


@pytest.fixture(autouse=True)
def sandbox_group():
    """Mounts grant the group `sbx install` creates."""
    from sbx.identity import SANDBOX_GROUP
    if winapi.is_elevated():
        winapi.create_local_group(SANDBOX_GROUP)


@pytest.mark.elevation
def test_create_bind_links(tmp_path):
    source = tmp_path / "backing"
    source.mkdir()
    (source / "data.txt").write_text("content")

    ws = tmp_path / "workspace"
    meta = tmp_path / "meta"
    sid = generate_sid()
    specs = [MountSpec(source=source, target="repo", sandbox_sid=sid)]

    create("test-sbx", specs, workspace_root=ws, meta_root=meta)
    try:
        target = ws / "test-sbx" / "repo"
        assert target.exists()
        assert (target / "data.txt").read_text() == "content"
    finally:
        destroy("test-sbx", workspace_root=ws, meta_root=meta)


@pytest.mark.elevation
def test_acls_set(tmp_path):
    source = tmp_path / "backing"
    source.mkdir()
    sid_str = generate_sid()

    ws = tmp_path / "workspace"
    meta = tmp_path / "meta"
    specs = [MountSpec(source=source, target="code", sandbox_sid=sid_str)]

    create("test-sbx", specs, workspace_root=ws, meta_root=meta)
    try:
        token = winapi.create_sandbox_token_from_sid(sid_str)
    except AttributeError:
        from sbx.tokens import create_sandbox_token
        token = create_sandbox_token(sid_str)

    try:
        winapi.impersonate_token(token)
        try:
            assert source.exists()
        finally:
            winapi.revert_to_self()
    finally:
        winapi.close_handle(token)
        destroy("test-sbx", workspace_root=ws, meta_root=meta)


@pytest.mark.elevation
def test_destroy_removes_bind_links(tmp_path):
    source = tmp_path / "backing"
    source.mkdir()

    ws = tmp_path / "workspace"
    meta = tmp_path / "meta"
    sid = generate_sid()
    specs = [MountSpec(source=source, target="repo", sandbox_sid=sid)]

    create("test-sbx", specs, workspace_root=ws, meta_root=meta)
    target = ws / "test-sbx" / "repo"
    assert target.exists()

    destroy("test-sbx", workspace_root=ws, meta_root=meta)
    assert not target.exists()


@pytest.mark.elevation
def test_destroy_cleans_acls(tmp_path):
    source = tmp_path / "backing"
    source.mkdir()
    sid_str = generate_sid()

    ws = tmp_path / "workspace"
    meta = tmp_path / "meta"
    specs = [MountSpec(source=source, target="code", sandbox_sid=sid_str)]

    import subprocess

    def acl() -> str:
        return subprocess.run(
            ["icacls", str(source)], capture_output=True, text=True, check=True,
        ).stdout

    create("test-sbx", specs, workspace_root=ws, meta_root=meta)
    assert sid_str in acl()
    destroy("test-sbx", workspace_root=ws, meta_root=meta)
    assert sid_str not in acl()


@pytest.mark.elevation
def test_leftover_cleanup(tmp_path):
    source = tmp_path / "backing"
    source.mkdir()
    (source / "data.txt").write_text("content")

    ws = tmp_path / "workspace"
    meta = tmp_path / "meta"
    sid = generate_sid()
    specs = [MountSpec(source=source, target="repo", sandbox_sid=sid)]

    target = ws / "test-sbx" / "repo"
    target.mkdir(parents=True)
    winapi.create_bind_link(str(target), str(source))

    create("test-sbx", specs, workspace_root=ws, meta_root=meta)
    try:
        assert (target / "data.txt").read_text() == "content"
    finally:
        destroy("test-sbx", workspace_root=ws, meta_root=meta)


# --- reconciliation ------------------------------------------------------

from sbx import mounts
from sbx.mounts import MountRepair, inspect, repair


def _meta_of(meta_root, name, specs):
    mounts._save_meta(name, specs, meta_root)


def _targets(specs):
    return sorted((s.target, str(s.source)) for s in specs)


def test_inspect_diff(tmp_path, monkeypatch):
    """Test 121: config vs metadata → add / remove / changed = remove + add."""
    monkeypatch.setattr(mounts, "_group_sid", lambda: "S-1-5-32-545")
    monkeypatch.setattr(mounts, "_has_aces", lambda source, sids: True)
    monkeypatch.setattr(mounts, "_link_live", lambda virtual, backing: True)
    meta, sid = tmp_path / "meta", "S-1-42-1-2-3-4"
    a, b, c, c2 = (tmp_path / n for n in ("a", "b", "c", "c2"))
    _meta_of(meta, "s", [MountSpec(a, "keep", sid), MountSpec(b, "drop", sid),
                         MountSpec(c, "moved", sid)])
    config = [MountSpec(a, "keep", sid), MountSpec(c2, "moved", sid),
              MountSpec(b, "new", sid)]

    r = inspect("s", config, workspace_root=tmp_path / "ws", meta_root=meta)
    assert _targets(r.add) == _targets([MountSpec(c2, "moved", sid), MountSpec(b, "new", sid)])
    assert _targets(r.remove) == _targets([MountSpec(b, "drop", sid), MountSpec(c, "moved", sid)])
    assert r.regrant == [] and r.relink == []
    assert not r.empty()

    same = [MountSpec(a, "keep", sid), MountSpec(b, "drop", sid), MountSpec(c, "moved", sid)]
    assert inspect("s", same, workspace_root=tmp_path / "ws", meta_root=meta).empty()


def test_repair_roundtrips_through_json():
    """repair_mounts crosses the elevation boundary as JSON."""
    s = MountSpec(Path("C:/x"), "t", "S-1-42-1-2-3-4")
    r = MountRepair(add=[s], regrant=[s])
    assert MountRepair.from_dict(r.to_dict()) == r


def _group_or_skip():
    try:
        return mounts._group_sid()
    except Exception:
        pytest.skip("sbx-users group missing — run sbx install")


@pytest.mark.integration
def test_inspect_flags_missing_aces(tmp_path):
    """Test 122: a source missing either ACE → regrant; carrying both → nothing.
    Unprivileged: the test owns the dirs, so it may edit their DACLs."""
    group = _group_or_skip()
    sid = generate_sid()
    both, only_sid, neither = (tmp_path / n for n in ("both", "only_sid", "neither"))
    for d in (both, only_sid, neither):
        d.mkdir()
    for path, sids in ((both, (sid, group)), (only_sid, (sid,))):
        for s in sids:
            mounts._set_access(str(path), s, grant=True)
    specs = [MountSpec(both, "both", sid), MountSpec(only_sid, "only_sid", sid),
             MountSpec(neither, "neither", sid)]
    meta = tmp_path / "meta"
    _meta_of(meta, "s", specs)

    ws = tmp_path / "ws"
    r = inspect("s", specs, workspace_root=ws, meta_root=meta)
    assert sorted(s.target for s in r.regrant) == ["neither", "only_sid"]


@pytest.mark.elevation
def test_inspect_flags_dead_links(tmp_path):
    """Test 123: a removed bind link → relink; a live one → nothing."""
    live, dead = tmp_path / "live", tmp_path / "dead"
    for d in (live, dead):
        d.mkdir()
    ws, meta, sid = tmp_path / "ws", tmp_path / "meta", generate_sid()
    specs = [MountSpec(live, "live", sid), MountSpec(dead, "dead", sid)]
    create("s", specs, workspace_root=ws, meta_root=meta)
    try:
        winapi.remove_bind_link(str(ws / "s" / "dead"))
        r = inspect("s", specs, workspace_root=ws, meta_root=meta)
        assert [s.target for s in r.relink] == ["dead"]
        assert r.regrant == [] and r.add == [] and r.remove == []
    finally:
        destroy("s", workspace_root=ws, meta_root=meta)


@pytest.mark.elevation
def test_repair_applies_everything(tmp_path):
    """Test 124: repair applies every list and rewrites metadata — inspect is then empty."""
    group = _group_or_skip()
    dirs = {n: tmp_path / n for n in ("kept", "dead", "stripped", "dropped", "new")}
    for d in dirs.values():
        d.mkdir()
        (d / "f.txt").write_text(d.name)
    ws, meta, sid = tmp_path / "ws", tmp_path / "meta", generate_sid()
    old = [MountSpec(dirs[n], n, sid) for n in ("kept", "dead", "stripped", "dropped")]
    create("s", old, workspace_root=ws, meta_root=meta)
    try:
        winapi.remove_bind_link(str(ws / "s" / "dead"))
        for s in (sid, group):
            mounts._set_access(str(dirs["stripped"]), s, grant=False)
        config = [MountSpec(dirs[n], n, sid) for n in ("kept", "dead", "stripped", "new")]

        r = inspect("s", config, workspace_root=ws, meta_root=meta)
        assert not r.empty()
        repair("s", r, workspace_root=ws, meta_root=meta)

        assert inspect("s", config, workspace_root=ws, meta_root=meta).empty()
        for n in ("kept", "dead", "stripped", "new"):
            assert (ws / "s" / n / "f.txt").read_text() == n
        assert not (ws / "s" / "dropped").exists()
        assert sid not in winapi.file_dacl_sddl(str(dirs["dropped"]))
    finally:
        destroy("s", workspace_root=ws, meta_root=meta)
