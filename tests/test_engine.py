import json
import shutil
import time
from datetime import datetime
from pathlib import Path
from unittest import mock

import pytest

from sbx.config import NetworkPreset, ShellKind
from sbx.engine import Engine
from sbx.errors import ProcessError, SandboxError
from sbx.store import SandboxRecord, SandboxState, Session, Store


@pytest.fixture
def tmp_store(tmp_path):
    return Store(tmp_path / "test-store.json")


@pytest.fixture
def engine(tmp_store):
    return Engine(store=tmp_store)


@pytest.fixture
def tmp_project(tmp_path):
    project = tmp_path / "myproject"
    project.mkdir()
    return project.resolve()


@pytest.fixture
def config_path(tmp_project):
    config_dir = tmp_project / ".sandbox"
    config_dir.mkdir()
    config_file = config_dir / "config.json"
    config_file.write_text(json.dumps({
        "mounts": [{"source": str(tmp_project), "target": "repo"}],
        "shell": "cmd",
        "network": "none",
    }))
    return config_file


def fake_elevated(op, args=None):
    """run_elevated stand-in: register_sandbox answers like the real op."""
    if op == "register_sandbox":
        name = args["sandbox_name"]
        return {"account": f"sbx-{name}", "profile_path": f"C:/Users/sbx-{name}"}
    return {}


def _start(engine, sandbox):
    return engine.run_session(engine.prepare_start(sandbox))


def _make_record(project_path, name="test", state=SandboxState.registered):
    return SandboxRecord(
        project_path=Path(project_path),
        name=name,
        state=state,
        account=f"sbx-{name}",
        profile_path=Path(f"C:/Users/sbx-{name}"),
        config_path=Path(project_path) / ".sandbox" / "config.json",
        sessions=[],
        created_at=datetime.now(),
    )


def test_init_and_register(engine, tmp_project):
    """Test 58: Init scaffolds config, register reads it back."""
    engine.init(tmp_project)
    config_file = tmp_project / ".sandbox" / "config.json"
    assert config_file.exists()

    with mock.patch("sbx.engine.run_elevated", side_effect=fake_elevated):
        record = engine.register(config_file.parent.parent)

    assert record.name == tmp_project.name
    assert record.state == SandboxState.registered
    assert record.account == f"sbx-{tmp_project.name}"
    assert record.profile_path == Path(f"C:/Users/sbx-{tmp_project.name}")


def test_register_invalid_config(engine, tmp_path):
    """Test 59: Register with invalid config path fails before touching state."""
    with pytest.raises(SandboxError, match="config not found"):
        engine.register(tmp_path)  # a folder with no .sandbox/config.json


def test_register_duplicate_name(engine, config_path, tmp_path):
    """Test 60: Register with duplicate sandbox name is rejected."""
    with mock.patch("sbx.engine.run_elevated", side_effect=fake_elevated):
        engine.register(config_path.parent.parent, name="dupe")

    config2_dir = tmp_path / "proj2" / ".sandbox"
    config2_dir.mkdir(parents=True)
    config2 = config2_dir / "config.json"
    config2.write_text(json.dumps({
        "mounts": [{"source": str(tmp_path / "proj2"), "target": "repo"}],
        "shell": "cmd",
        "network": "none",
    }))
    (tmp_path / "proj2").mkdir(exist_ok=True)

    with mock.patch("sbx.engine.run_elevated", side_effect=fake_elevated):
        with pytest.raises(SandboxError, match="already exists"):
            engine.register(config2.parent.parent, name="dupe")


def test_start_missing_shell(engine, config_path, tmp_project):
    """Test 61: Start with missing shell refuses with message."""
    config_path.write_text(json.dumps({
        "mounts": [{"source": str(tmp_project), "target": "repo"}],
        "shell": "pwsh",
        "network": "none",
    }))

    with mock.patch("sbx.engine.run_elevated", side_effect=fake_elevated):
        engine.register(config_path.parent.parent)

    with mock.patch("sbx.process.resolve_shell", side_effect=SandboxError("shell not found: pwsh")):
        with pytest.raises(SandboxError, match="shell not found"):
            engine.prepare_start(tmp_project)


def test_unregister_running_sandbox(engine, config_path, tmp_project):
    """Test 62: Unregister a running sandbox stops it first."""
    with mock.patch("sbx.engine.run_elevated", side_effect=fake_elevated):
        engine.register(config_path.parent.parent)

    engine.store.add_session(tmp_project, Session("s1", 9999, "job-s1"))

    with mock.patch.object(engine, "stop") as mock_stop:
        with mock.patch("sbx.engine.run_elevated", side_effect=fake_elevated):
            engine.unregister(tmp_project)

    mock_stop.assert_called_once()
    assert engine.store.get(tmp_project) is None


def test_list_sandboxes(engine, config_path, tmp_project, tmp_path):
    """Test 63: List returns all sandboxes with correct states."""
    with mock.patch("sbx.engine.run_elevated", side_effect=fake_elevated):
        engine.register(config_path.parent.parent, name="sb1")

    records = engine.list()
    assert len(records) == 1
    assert records[0].name == "sb1"
    assert records[0].state == SandboxState.registered


def test_status_running(engine, config_path, tmp_project):
    """Test 64: Status on a running sandbox includes live PIDs."""
    with mock.patch("sbx.engine.run_elevated", side_effect=fake_elevated):
        engine.register(config_path.parent.parent)

    engine.store.add_session(tmp_project, Session("s1", 1234, "job-s1"))
    engine.store.add_session(tmp_project, Session("s2", 5678, "job-s2"))

    members = {"job-s1": [1234, 11], "job-s2": [22]}
    with mock.patch("sbx.process.session_pids", side_effect=members.get):
        info = engine.status(tmp_project)
    assert info["state"] == "running"
    assert info["sessions"] == {"s1": [1234, 11], "s2": [5678, 22]}


def test_install_warns_missing_shells(engine):
    """Test 65: Install reports warnings for shells not found."""
    with mock.patch("sbx.engine.run_elevated", return_value={"installed": True}):
        with mock.patch("shutil.which", return_value=None):
            result = engine.install()

    assert len(result["warnings"]) > 0
    assert any("shell not found" in w for w in result["warnings"])


@pytest.mark.integration
def test_interactive_shell(tmp_path):
    """Test 68: Engine.start returns a handle providing an interactive shell."""
    from sbx import winapi
    from sbx.elevation import run_elevated

    # A real account (and the group's runner grants); register's own
    # elevated mount step stays mocked.
    try:
        account = run_elevated("setup_test_env", {"sandbox_name": "itest"})
    except Exception as e:
        pytest.skip(f"cannot set up test environment: {e}")

    store = Store(tmp_path / "store.json")
    engine = Engine(store=store)

    project = (tmp_path / "itest").resolve()
    project.mkdir()
    config_dir = project / ".sandbox"
    config_dir.mkdir()
    config_file = config_dir / "config.json"
    config_file.write_text(json.dumps({
        "mounts": [{"source": str(project), "target": "repo"}],
        "shell": "cmd",
        "network": "none",
    }))

    with mock.patch("sbx.engine.run_elevated", return_value=account):
        engine.register(config_file.parent.parent, name="itest")

    handle = _start(engine, project)
    try:
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline:
            if winapi.peek_pipe(handle.pipe_out) > 0:
                winapi.read_file(handle.pipe_out, winapi.peek_pipe(handle.pipe_out))
                break
            time.sleep(0.2)

        winapi.write_file(handle.pipe_in, b"echo INTERACTIVE_OK\r\n")

        output = b""
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline:
            avail = winapi.peek_pipe(handle.pipe_out)
            if avail > 0:
                output += winapi.read_file(handle.pipe_out, avail)
                if b"INTERACTIVE_OK" in output:
                    break
            time.sleep(0.2)

        assert b"INTERACTIVE_OK" in output
    finally:
        engine.stop(project)
        winapi.wait_for_process(handle.runner_process)
        handle.close()
        run_elevated("unregister_sandbox", {
            "sandbox_name": "itest", "account": account["account"],
            "workspace_root": account["profile_path"]})


def test_resolve_by_name_project_or_config(engine, config_path, tmp_project):
    """[name] accepts the sandbox name, the project path, or its config path."""
    with mock.patch("sbx.engine.run_elevated", side_effect=fake_elevated):
        engine.register(config_path.parent.parent, name="alias")
    for ref in ("alias", str(tmp_project), str(config_path)):
        assert engine.status(ref)["name"] == "alias", ref


def test_resolve_unknown(engine):
    with pytest.raises(SandboxError, match="no sandbox"):
        engine.status("nope-not-a-sandbox")


def _registered_specs(elevated) -> list[dict]:
    """The mount specs `register` sent to the elevated helper."""
    return elevated.call_args.args[1]["specs"]


def test_register_takes_project_folder(engine, config_path, tmp_project):
    """Test 109: `register <folder>` reads <folder>/.sandbox/config.json."""
    with mock.patch("sbx.engine.run_elevated", side_effect=fake_elevated) as elevated:
        record = engine.register(tmp_project)
    assert record.project_path == tmp_project
    assert record.config_path == config_path
    assert _registered_specs(elevated)[0]["source"] == str(tmp_project)


def test_register_defaults_to_current_folder(engine, config_path, tmp_project, monkeypatch):
    """Test 109: no argument means the current folder."""
    monkeypatch.chdir(tmp_project)
    with mock.patch("sbx.engine.run_elevated", side_effect=fake_elevated):
        assert engine.register().project_path == tmp_project


def test_register_config_override_keeps_project_root(engine, tmp_project, tmp_path):
    """Test 109: --config overrides the file; `.` still means the project folder."""
    other = tmp_path / "elsewhere" / "cfg.json"
    other.parent.mkdir()
    other.write_text(json.dumps({
        "mounts": [{"source": ".", "target": "repo"}], "shell": "cmd",
    }))
    with mock.patch("sbx.engine.run_elevated", side_effect=fake_elevated) as elevated:
        record = engine.register(tmp_project, config_path=other)
    assert record.project_path == tmp_project
    assert record.config_path == other.resolve()
    assert _registered_specs(elevated)[0]["source"] == str(tmp_project)


def test_register_rejects_a_file_as_project(engine, config_path):
    """Test 109: a file where the folder goes points the user to --config."""
    with pytest.raises(SandboxError, match="--config"):
        engine.register(config_path)


# --- start: reconciliation and sessions ----------------------------------

import types

from sbx.mounts import MountRepair, MountSpec


class Launch:
    """Stubs the Windows side of Engine.start; records what happened."""

    def __init__(self):
        self.count = 0
        self.repair = MountRepair()
        self.alive = set()

    def start_sandbox(self, **kwargs):
        self.count += 1
        pid = 1000 + self.count
        self.alive.add(pid)
        return types.SimpleNamespace(
            runner_pid=pid, job_name=f"job-{self.count}", session=f"s{self.count}",
            close=lambda: None,
        )


@pytest.fixture
def launch(monkeypatch):
    stub = Launch()
    monkeypatch.setattr("sbx.engine.is_installed", lambda: True)
    monkeypatch.setattr("sbx.engine.resolve_shell", lambda shell: "cmd.exe")
    monkeypatch.setattr("sbx.process.start_sandbox", stub.start_sandbox)
    monkeypatch.setattr("sbx.mounts.inspect", lambda name, specs, **kw: stub.repair)
    monkeypatch.setattr("sbx.winapi.account_sid", lambda name: "S-1-5-21-1-2-3-1001")
    monkeypatch.setattr("sbx.mounts.differs", lambda name, specs: False)
    monkeypatch.setattr("sbx.winapi.process_alive", lambda pid: pid in stub.alive)
    monkeypatch.setattr("sbx.network.deregister_sandbox", lambda job: None)
    monkeypatch.setattr("sbx.process.stop_job", lambda job: None)
    monkeypatch.setattr("sbx.network.ensure_proxy_running", lambda: None)
    monkeypatch.setattr("sbx.proxy.read_pid_file", lambda: {"proxy_port": 47480})
    stub.registered = []
    monkeypatch.setattr("sbx.network.register_sandbox",
                        lambda job, preset: stub.registered.append((job, preset)))
    return stub


@pytest.fixture
def registered(engine, config_path, tmp_project):
    with mock.patch("sbx.engine.run_elevated", side_effect=fake_elevated):
        engine.register(tmp_project)
    return tmp_project


def test_start_without_sandbox_points_to_register(engine, launch, tmp_project):
    """Test 127: no record for the folder → error naming sbx register."""
    with mock.patch("sbx.engine.run_elevated") as elevated:
        with pytest.raises(SandboxError, match="sbx register"):
            engine.prepare_start(tmp_project)
    elevated.assert_not_called()
    assert launch.count == 0


def test_start_before_install_points_to_install(engine, launch, registered, monkeypatch):
    """Test 128: not installed → error naming sbx install."""
    monkeypatch.setattr("sbx.engine.is_installed", lambda: False)
    with mock.patch("sbx.engine.run_elevated") as elevated:
        with pytest.raises(SandboxError, match="sbx install"):
            engine.prepare_start(registered)
    elevated.assert_not_called()
    assert launch.count == 0


def test_start_elevates_only_on_drift(engine, launch, registered):
    """Test 129: nothing to fix → no elevation; drift → one repair_mounts."""
    with mock.patch("sbx.engine.run_elevated") as elevated:
        _start(engine, registered)
    elevated.assert_not_called()
    engine.stop(registered)

    launch.repair = MountRepair(relink=[MountSpec(registered, "repo", "S-1-42-1-2-3-4")])
    with mock.patch("sbx.engine.run_elevated", return_value={}) as elevated:
        prepared = engine.prepare_start(registered)
    assert launch.count == 1  # the first start only: prepare launches nothing
    assert not prepared.attaching
    elevated.assert_called_once()
    assert elevated.call_args.args[0] == "repair_mounts"
    assert elevated.call_args.args[1]["repair"] == launch.repair.to_dict()


def test_start_on_running_sandbox_attaches(engine, launch, registered, monkeypatch):
    """Test 130: attaching; no reconciliation, nothing launched; run_session → two sessions."""
    _start(engine, registered)
    events = []
    monkeypatch.setattr("sbx.mounts.inspect", lambda *a, **kw: events.append("inspect"))
    with mock.patch("sbx.engine.run_elevated") as elevated:
        prepared = engine.prepare_start(registered)
    assert prepared.attaching and not prepared.mounts_differ
    assert events == [] and launch.count == 1
    engine.run_session(prepared)
    elevated.assert_not_called()
    rec = engine.store.get(registered)
    assert rec.state == SandboxState.running
    assert [s.id for s in rec.sessions] == ["s1", "s2"]


def test_attach_warns_when_mounts_changed(engine, launch, registered, monkeypatch, caplog):
    """Test 131: attach with changed config mounts → mounts_differ, warning, mounts untouched."""
    _start(engine, registered)
    monkeypatch.setattr("sbx.mounts.differs", lambda name, specs: True)
    with mock.patch("sbx.engine.run_elevated") as elevated:
        prepared = engine.prepare_start(registered)
    assert prepared.attaching and prepared.mounts_differ
    elevated.assert_not_called()
    assert any("once all sessions" in r.getMessage() for r in caplog.records)


def test_session_ended_keeps_other_sessions(engine, launch, registered):
    """Test 132: one of two sessions ends → still running; the last → stopped."""
    _start(engine, registered)
    _start(engine, registered)
    deregistered = []
    with mock.patch("sbx.network.deregister_sandbox", side_effect=deregistered.append):
        engine.session_ended(registered, "s1")
        rec = engine.store.get(registered)
        assert rec.state == SandboxState.running
        assert [s.id for s in rec.sessions] == ["s2"]
        engine.session_ended(registered, "s2")
    assert deregistered == ["job-1", "job-2"]
    assert engine.store.get(registered).state == SandboxState.stopped


def test_start_prunes_dead_sessions(engine, launch, registered):
    """Test 133: running with dead runners → pruned, reconciled, fresh start."""
    engine.store.add_session(registered, Session("dead", 4242, "job-dead"))
    inspected = []
    with mock.patch("sbx.mounts.inspect",
                    side_effect=lambda *a, **kw: inspected.append(1) or MountRepair()):
        prepared = engine.prepare_start(registered)
    assert not prepared.attaching
    engine.run_session(prepared)
    assert inspected == [1]
    assert [s.id for s in engine.store.get(registered).sessions] == ["s1"]


def test_stop_ends_every_session(engine, launch, registered):
    """Stop terminates every session's Job Object and marks the sandbox stopped."""
    _start(engine, registered)
    _start(engine, registered)
    with mock.patch("sbx.process.stop_job") as stop_job:
        engine.stop(registered)
    assert sorted(c.args[0] for c in stop_job.call_args_list) == ["job-1", "job-2"]
    rec = engine.store.get(registered)
    assert rec.state == SandboxState.stopped and rec.sessions == []


def test_on_elevate_called_before_each_prompt(tmp_store, config_path, tmp_project):
    """E5: on_elevate gets the operation name right before each run_elevated."""
    events = []
    engine = Engine(store=tmp_store, on_elevate=lambda op: events.append(("prompt", op)))
    with mock.patch("sbx.engine.run_elevated",
                    side_effect=lambda op, args=None: events.append(("run", op)) or fake_elevated(op, args)):
        engine.register(tmp_project)
        engine.unregister(tmp_project)
    assert events == [
        ("prompt", "register_sandbox"), ("run", "register_sandbox"),
        ("prompt", "unregister_sandbox"), ("run", "unregister_sandbox"),
    ]


def test_is_installed_and_shell_found(engine, monkeypatch):
    """The TUI asks the engine, not identity/process, what this machine has."""
    monkeypatch.setattr("sbx.engine.is_installed", lambda: True)
    assert engine.is_installed()
    monkeypatch.setattr("sbx.engine.resolve_shell",
                        lambda kind: "cmd.exe" if kind == ShellKind.cmd else
                        (_ for _ in ()).throw(ProcessError("shell not found")))
    assert engine.shell_found(ShellKind.cmd)
    assert not engine.shell_found(ShellKind.pwsh)


def test_register_checks_name_rules_before_elevating(engine, tmp_path):
    """Test 147: a folder name breaking a rule, with no --name → refused,
    naming the rule and --name; nothing elevated."""
    project = tmp_path / "a-folder-name-far-too-long"
    (project / ".sandbox").mkdir(parents=True)
    (project / ".sandbox" / "config.json").write_text(json.dumps(
        {"mounts": [{"source": ".", "target": "repo"}], "shell": "cmd"}))
    with mock.patch("sbx.engine.run_elevated") as elevated:
        with pytest.raises(SandboxError, match="at most 16 characters.*--name"):
            engine.register(project)
    elevated.assert_not_called()


def test_register_case_only_clash(engine, config_path, tmp_project, tmp_path):
    """Test 147: a name differing only in case from an existing sandbox clashes."""
    with mock.patch("sbx.engine.run_elevated", side_effect=fake_elevated):
        engine.register(tmp_project, name="MyProj")
    other = tmp_path / "other"
    (other / ".sandbox").mkdir(parents=True)
    (other / ".sandbox" / "config.json").write_text(json.dumps(
        {"mounts": [{"source": ".", "target": "repo"}], "shell": "cmd"}))
    with mock.patch("sbx.engine.run_elevated") as elevated:
        with pytest.raises(SandboxError, match="already exists"):
            engine.register(other, name="myproj")
    elevated.assert_not_called()


def test_register_sends_account_less_specs(engine, config_path, tmp_project):
    """register_sandbox gets source/target only; the account comes back from it."""
    with mock.patch("sbx.engine.run_elevated", side_effect=fake_elevated) as elevated:
        record = engine.register(tmp_project)
    op, args = elevated.call_args.args
    assert op == "register_sandbox"
    assert args["sandbox_name"] == tmp_project.name
    assert args["specs"] == [{"source": str(tmp_project), "target": "repo"}]
    assert record.account == f"sbx-{tmp_project.name}"


def test_unregister_sends_account_and_workspace(engine, config_path, tmp_project):
    with mock.patch("sbx.engine.run_elevated", side_effect=fake_elevated):
        engine.register(tmp_project)
    with mock.patch("sbx.engine.run_elevated", side_effect=fake_elevated) as elevated:
        engine.unregister(tmp_project)
    op, args = elevated.call_args.args
    assert op == "unregister_sandbox"
    assert args == {"sandbox_name": tmp_project.name, "account": f"sbx-{tmp_project.name}",
                    "workspace_root": f"C:{chr(92)}Users{chr(92)}sbx-{tmp_project.name}"}


def test_start_legacy_record_refused(engine, tmp_project, launch):
    """A record from the shared-account model can't start; unregister it."""
    legacy = _make_record(tmp_project, name="old", state=SandboxState.stopped)
    legacy.account = ""
    engine.store.add(legacy)
    with pytest.raises(SandboxError, match="older sbx"):
        engine.prepare_start(tmp_project)


def test_name_problem(engine):
    """The TUI asks the engine whether a name is usable."""
    assert engine.name_problem("ok-name") is None
    assert "16 characters" in engine.name_problem("x" * 17)


def test_every_session_registers_with_the_proxy(engine, launch, registered):
    """Test 149: preset none registers too (policy none), so the proxy never
    takes a sandbox process for an unknown caller."""
    _start(engine, registered)
    assert launch.registered == [("job-1", NetworkPreset.none)]
