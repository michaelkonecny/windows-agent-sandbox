"""Start system tests: a folder without a sandbox (110), start reconciliation
(111-116), and sessions / attach (117-119)."""
from __future__ import annotations

import shutil
import threading
import time
from pathlib import Path

import pytest

import hostwin
from probes import Shell
from syshelp import (
    SBX_TYPED, WORKSPACE, LiveSession, configure, enter_sandbox, job_names, leave_sandbox,
    open_console, run_session, sbx, sbx_list, sbx_status, wait_until, write_config,
)

CMD = Shell("cmd")
NOTICE = "sandbox already running. attaching to it.."


def _dir(parent: Path, name: str) -> Path:
    """A mount source holding `<name>.txt`."""
    d = parent / name
    d.mkdir(exist_ok=True)
    (d / f"{name}.txt").write_text(name, encoding="utf-8")
    return d


def _mounts(**targets: Path) -> list[dict]:
    return [{"source": ".", "target": "repo"}] + [
        {"source": str(src), "target": t} for t, src in targets.items()
    ]


@pytest.fixture
def fresh(installed, request):
    """A registered, stopped sandbox for one test; unregistered afterwards."""
    project = installed.project(f"sbxsys-{request.node.name.split('_')[1]}")
    yield project
    sbx("stop", str(project.path))
    if project.name in sbx_list():
        sbx("unregister", str(project.path))


def _create(project, mounts: list[dict], network: str = "none") -> None:
    write_config(project.path, mounts, CMD.name, network)
    sbx("register", str(project.path), check=True)


def _has_group_ace(path: Path) -> bool:
    """icacls names the sbx-users group rather than printing its SID."""
    return hostwin.acl_mentions(str(path), "sbx-users")


def _owner(pid: int) -> str:
    try:
        return hostwin.process_owner(pid).lower()
    except OSError:
        return "?"  # an elevated process may refuse the query; it isn't the runner


class ElevationWatch:
    """Records python children of a process while it runs that aren't the
    runner. Both the elevation helper (UAC `runas`) and the runner
    (`CreateProcessWithLogonW`) get `sbx start` as parent; only the runner
    runs as sbx-user."""

    def __init__(self, pid: int) -> None:
        self.pid = pid
        self.seen: set[int] = set()
        self._stop = threading.Event()
        self._thread = threading.Thread(target=self._poll, daemon=True)
        self._thread.start()

    def _poll(self) -> None:
        while not self._stop.is_set():
            self.seen |= {p for p, exe in hostwin.children(self.pid)
                          if exe.lower().startswith("python") and p not in self.seen
                          and _owner(p) != "sbx-user"}
            time.sleep(0.02)

    def stop(self) -> set[int]:
        self._stop.set()
        self._thread.join()
        return self.seen


def _watched_session(project: Path, lines: list[str]) -> tuple[dict[str, str], set[int]]:
    """A piped session running `lines`; returns its probes and the python
    children `sbx start` launched meanwhile."""
    s = LiveSession(project, CMD)
    watch = ElevationWatch(s.proc.pid)
    try:
        s.send([*lines, CMD.ready()])
        s.wait_probe("ready")
    finally:
        seen = watch.stop()
    assert s.close() == 0
    return s.probes(), seen


def test_110_start_without_sandbox(installed):
    project = installed.project("sbxsys-nocreate")
    write_config(project.path, _mounts(), CMD.name, "none")
    res = sbx("start", str(project.path), input="exit\n")
    assert res.returncode == 1, res.stdout + res.stderr
    lines = res.stderr.strip().splitlines()
    assert len(lines) == 1 and lines[0].startswith("error:"), res.stderr
    assert "sbx register" in lines[0]
    assert "Traceback" not in res.stderr
    assert project.name not in sbx_list()
    assert not (WORKSPACE / project.name).exists()


def test_111_mount_added_and_removed(fresh):
    extra, added = _dir(fresh.path.parent, "sbxsys-111-extra"), _dir(fresh.path.parent, "sbxsys-111-added")
    _create(fresh, _mounts(extra=extra))
    sid = sbx_status(fresh.path)["sid"]
    assert hostwin.acl_mentions(str(extra), sid)

    configure(fresh.path, mounts=_mounts(added=added))
    res = run_session(fresh.path, CMD, [
        CMD.list_dir("added", WORKSPACE / fresh.name / "added", "sbxsys-111-added.txt"),
        CMD.list_dir("extra", WORKSPACE / fresh.name / "extra", "sbxsys-111-extra.txt"),
    ])
    res.expect("added", "OK")
    res.expect("extra", "DENIED")
    assert not (WORKSPACE / fresh.name / "extra").exists(), "removed mount left in the workspace"
    assert not hostwin.acl_mentions(str(extra), sid), "removed mount's source kept the sandbox SID"


def test_112_mount_source_changed(fresh):
    old, new = _dir(fresh.path.parent, "sbxsys-112-old"), _dir(fresh.path.parent, "sbxsys-112-new")
    _create(fresh, _mounts(data=old))
    sid = sbx_status(fresh.path)["sid"]

    configure(fresh.path, mounts=_mounts(data=new))
    res = run_session(fresh.path, CMD, [
        CMD.list_dir("new", WORKSPACE / fresh.name / "data", "sbxsys-112-new.txt"),
        CMD.list_dir("old", WORKSPACE / fresh.name / "data", "sbxsys-112-old.txt"),
    ])
    res.expect("new", "OK")
    res.expect("old", "DENIED")
    assert not hostwin.acl_mentions(str(old), sid), "old source kept the sandbox SID"
    assert not _has_group_ace(old), "old source kept the group ACE"


def test_113_source_recreated(fresh):
    data = _dir(fresh.path.parent, "sbxsys-113-data")
    _create(fresh, _mounts(data=data))
    sid = sbx_status(fresh.path)["sid"]

    shutil.rmtree(data)
    _dir(fresh.path.parent, "sbxsys-113-data")  # same files, fresh DACL
    assert not hostwin.acl_mentions(str(data), sid)

    ws_data = WORKSPACE / fresh.name / "data"
    res = run_session(fresh.path, CMD, [
        CMD.read("read", ws_data / "sbxsys-113-data.txt", "sbxsys-113-data"),
        CMD.write("write", ws_data / "probe.txt", "written"),
    ])
    res.expect("read", "OK")
    res.expect("write", "OK")
    assert hostwin.acl_mentions(str(data), sid), "sandbox SID not re-granted"
    assert _has_group_ace(data), "group ACE not re-granted"


def test_114_bind_link_lost(fresh):
    _create(fresh, _mounts())
    repo = WORKSPACE / fresh.name / "repo"
    hostwin.remove_bind_link(str(repo))
    assert not (repo / "secret.txt").exists(), "bind link survived removal"

    found, elevated = _watched_session(fresh.path, [
        CMD.list_dir("repo", repo, "secret.txt"),
    ])
    assert found.get("repo") == "OK", "bind link not re-created"
    # Also proves ElevationWatch sees the helper — test 115 relies on it.
    assert elevated, "repair ran without an elevation helper child of sbx start"


def test_115_nothing_changed_no_elevation(fresh):
    _create(fresh, _mounts())
    run_session(fresh.path, CMD, [CMD.ready()]).expect("ready", "OK")

    found, elevated = _watched_session(fresh.path, [])
    assert found.get("ready") == "OK"
    assert not elevated, f"sbx start launched an elevation helper: {elevated}"


def test_116_mount_source_deleted(fresh):
    gone = _dir(fresh.path.parent, "sbxsys-116-gone")
    _create(fresh, _mounts(gone=gone))
    shutil.rmtree(gone)

    res = sbx("start", str(fresh.path), input="exit\n")
    assert res.returncode == 1, res.stdout + res.stderr
    lines = res.stderr.strip().splitlines()
    assert len(lines) == 1 and lines[0].startswith("error:"), res.stderr
    assert "gone" in lines[0]
    assert sbx_list().get(fresh.name) != "running"
    assert not sbx_status(fresh.path)["sessions"]


def test_117_attach(fresh):
    _create(fresh, _mounts())
    first, second = open_console(), open_console()
    try:
        enter_sandbox(first, fresh.path, CMD)

        second.line(f"{SBX_TYPED} start {fresh.path}")
        second.line(CMD.set_prompt())
        second.expect(NOTICE, 60)
        noticed = time.monotonic()
        second.expect("SBX>", 60)
        assert time.monotonic() - noticed >= 0.9, "shell appeared before the 1 s notice"

        assert len(sbx_status(fresh.path)["sessions"]) == 2
        for c, (x, y) in ((first, (6, 7)), (second, (7, 11))):
            c.line(CMD.calc(x, y))
            c.expect(rf"^{x * y}\s*$")

        assert leave_sandbox(first, CMD) == 0
        second.line(CMD.calc(3, 3))
        second.expect(r"^9\s*$")
        assert wait_until(lambda: len(sbx_status(fresh.path)["sessions"]) == 1, 5)
        assert leave_sandbox(second, CMD) == 0
    finally:
        first.close()
        second.close()


def test_118_attach_keeps_old_mounts(fresh):
    added = _dir(fresh.path.parent, "sbxsys-118-added")
    _create(fresh, _mounts())
    ws_added = WORKSPACE / fresh.name / "added"
    first = LiveSession(fresh.path, CMD)
    try:
        first.send([CMD.ready()])
        assert first.wait_probe("ready") == "OK"
        configure(fresh.path, mounts=_mounts(added=added))

        res = run_session(fresh.path, CMD, [
            CMD.list_dir("added", ws_added, "sbxsys-118-added.txt"),
        ])
        res.expect("added", "DENIED")
        assert NOTICE in res.stderr
        assert "once all sessions" in res.stderr, res.stderr
    finally:
        assert first.close() == 0

    res = run_session(fresh.path, CMD, [
        CMD.list_dir("added", ws_added, "sbxsys-118-added.txt"),
    ])
    res.expect("added", "OK")


def test_119_two_sessions_network_and_stop(pair):
    b = pair.b
    configure(b.path, shell=CMD.name)
    sessions = [LiveSession(b.path, CMD) for _ in range(2)]
    try:
        for i, s in enumerate(sessions):
            s.send([CMD.http(f"api{i}", "https://api.anthropic.com"), CMD.background_child()])
            assert s.wait_probe(f"api{i}") == "OK"
        jobs = job_names(b.path)
        assert len(jobs) == 2
        assert wait_until(lambda: all(len(hostwin.job_pids(j)) >= 2 for j in jobs), 5), \
            "background children never joined their Job Objects"
        pids = {p for j in jobs for p in hostwin.job_pids(j)}
        pids |= {p for ps in sbx_status(b.path)["sessions"].values() for p in ps}

        res = sbx("stop", str(b.path))
        assert res.returncode == 0, res.stderr
        alive = lambda: [p for p in pids if hostwin.process_alive(p)]
        assert wait_until(lambda: not alive(), 5), f"still alive after stop: {alive()}"
        assert sbx_list().get(b.name) == "stopped"
    finally:
        for s in sessions:
            s.kill()
