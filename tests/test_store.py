import msvcrt
import os
import pytest
from datetime import datetime, timezone
from pathlib import Path

from sbx.store import Session, Store, SandboxRecord, SandboxState
from sbx.errors import StoreError


def _make_record(project_path=None, name="test-sandbox", **kwargs):
    defaults = dict(
        project_path=project_path or Path("C:/test/project"),
        name=name,
        state=SandboxState.registered,
        account="sbx-test-sandbox",
        profile_path=Path("C:/Users/sbx-test-sandbox"),
        config_path=Path("C:/test/project/.sandbox/config.json"),
        sessions=[],
        created_at=datetime.now(timezone.utc),
    )
    defaults.update(kwargs)
    return SandboxRecord(**defaults)


def test_add_and_get(store):
    rec = _make_record()
    store.add(rec)
    got = store.get(rec.project_path)
    assert got is not None
    assert got.name == rec.name
    assert got.account == rec.account
    assert got.profile_path == rec.profile_path


def test_get_by_name(store):
    rec = _make_record(name="my-sandbox")
    store.add(rec)
    got = store.get_by_name("my-sandbox")
    assert got is not None
    assert got.project_path == rec.project_path


def test_duplicate_name_rejected(store):
    store.add(_make_record(project_path=Path("C:/a"), name="dupe"))
    with pytest.raises(StoreError, match="dupe"):
        store.add(_make_record(project_path=Path("C:/b"), name="dupe"))


def test_list(store):
    assert store.list() == []
    store.add(_make_record(project_path=Path("C:/a"), name="a"))
    store.add(_make_record(project_path=Path("C:/b"), name="b"))
    assert len(store.list()) == 2


def test_update(store):
    rec = _make_record()
    store.add(rec)
    store.update(rec.project_path, state=SandboxState.stopped)
    assert store.get(rec.project_path).state == SandboxState.stopped


def test_remove(store):
    rec = _make_record()
    store.add(rec)
    store.remove(rec.project_path)
    assert store.get(rec.project_path) is None


def test_concurrent_lock(store, store_path):
    store_path.parent.mkdir(parents=True, exist_ok=True)
    store_path.write_text("{}")

    fd = os.open(str(store_path), os.O_RDWR | os.O_BINARY)
    msvcrt.locking(fd, msvcrt.LK_NBLCK, 1)
    try:
        with pytest.raises(StoreError, match="locked"):
            store.add(_make_record())
    finally:
        os.lseek(fd, 0, os.SEEK_SET)
        msvcrt.locking(fd, msvcrt.LK_UNLCK, 1)
        os.close(fd)


def _session(sid="aa", pid=1234):
    return Session(id=sid, runner_pid=pid, job_name=rf"Global\sbx-job-x-{sid}")


def test_add_session_marks_running(store):
    rec = _make_record()
    store.add(rec)
    store.add_session(rec.project_path, _session("aa"))
    store.add_session(rec.project_path, _session("bb", 5678))
    got = store.get(rec.project_path)
    assert got.state == SandboxState.running
    assert [s.id for s in got.sessions] == ["aa", "bb"]
    assert got.sessions[1].runner_pid == 5678


def test_remove_last_session_marks_stopped(store):
    rec = _make_record()
    store.add(rec)
    store.add_session(rec.project_path, _session("aa"))
    store.add_session(rec.project_path, _session("bb"))
    store.remove_session(rec.project_path, "aa")
    assert store.get(rec.project_path).state == SandboxState.running
    store.remove_session(rec.project_path, "bb")
    got = store.get(rec.project_path)
    assert got.state == SandboxState.stopped
    assert got.sessions == []


def test_record_from_before_sessions_loads(store, store_path):
    """Records written with `pids` / `job_handle` load with no sessions."""
    import json
    store_path.parent.mkdir(parents=True, exist_ok=True)
    store_path.write_text(json.dumps({"C:\old": {
        "project_path": "C:\old", "name": "old", "state": "running",
        "synthetic_sid": "S-1-42-1-2-3-4", "config_path": "C:\old\c.json",
        "pids": [42], "job_handle": None, "created_at": "2026-09-01T00:00:00",
    }}))
    assert store.get(Path("C:/old")).sessions == []


def test_record_from_before_register_rename_loads(store, store_path):
    """Test 135: a stored state of `created` loads as `registered`."""
    import json
    store_path.parent.mkdir(parents=True, exist_ok=True)
    store_path.write_text(json.dumps({"C:\\old": {
        "project_path": "C:\\old", "name": "old", "state": "created",
        "synthetic_sid": "S-1-42-1-2-3-4", "config_path": "C:\\old\\c.json",
        "sessions": [], "created_at": "2026-09-01T00:00:00",
    }}))
    assert store.get(Path("C:/old")).state == SandboxState.registered


def test_names_are_case_insensitive(store):
    """Account names are case-insensitive, so sandbox names are too."""
    store.add(_make_record(name="MyProj"))
    assert store.get_by_name("myproj").name == "MyProj"
    with pytest.raises(StoreError):
        store.add(_make_record(project_path=Path("C:/other"), name="myproj"))


def test_record_from_before_accounts_loads_as_legacy(store, store_path):
    """A shared-account record (synthetic SID, no account) loads flagged
    legacy, with the old workspace root, so uninstall can still clean it up."""
    import json
    store_path.parent.mkdir(parents=True, exist_ok=True)
    store_path.write_text(json.dumps({"C:\old": {
        "project_path": "C:\old", "name": "old", "state": "stopped",
        "synthetic_sid": "S-1-42-1-2-3-4", "config_path": "C:\old\c.json",
        "sessions": [], "created_at": "2026-09-01T00:00:00",
    }}))
    rec = store.get(Path("C:/old"))
    assert rec.legacy and rec.account == ""
    assert rec.profile_path == Path("C:/Users/sbx-user")
