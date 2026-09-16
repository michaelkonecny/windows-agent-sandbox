import json
import shutil
import time
from datetime import datetime
from pathlib import Path
from unittest import mock

import pytest

from sbx.config import NetworkPreset, ShellKind
from sbx.engine import Engine, NameCollision
from sbx.errors import SandboxError
from sbx.store import SandboxRecord, SandboxState, Store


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


def _make_record(project_path, name="test", state=SandboxState.created):
    return SandboxRecord(
        project_path=Path(project_path),
        name=name,
        state=state,
        account="sbx-test",
        config_path=Path(project_path) / ".sandbox" / "config.json",
        pids=[],
        job_handle=None,
        created_at=datetime.now(),
    )


def _elevated(**results):
    """Stand in for the UAC-elevated operations `create` performs.

    Returns whatever each operation is asked for, so the engine's own
    sequencing is what gets tested rather than Windows account creation.
    """
    def run(operation, args=None):
        if operation == "create_account":
            return {"account": f"sbx-{args['name']}"}
        return results.get(operation, {"ok": True})
    return run


def test_init_and_create(engine, tmp_project):
    """Init scaffolds config, create reads it back."""
    engine.init(tmp_project)
    config_file = tmp_project / ".sandbox" / "config.json"
    assert config_file.exists()

    with mock.patch("sbx.engine.run_elevated", side_effect=_elevated()):
        record = engine.create(config_file)

    assert record.name == tmp_project.name
    assert record.state == SandboxState.created
    assert record.account == f"sbx-{tmp_project.name}"


def test_create_derives_the_name_from_the_project_directory(engine, tmp_path):
    """Truncated to 12, not cut at a segment boundary."""
    project = tmp_path / "windows-agent-sandbox"
    (project / ".sandbox").mkdir(parents=True)
    config = project / ".sandbox" / "config.json"
    config.write_text(json.dumps({
        "mounts": [{"source": str(project), "target": "repo"}],
        "shell": "cmd", "network": "none",
    }))

    with mock.patch("sbx.engine.run_elevated", side_effect=_elevated()):
        record = engine.create(config)

    assert record.name == "windows-agen"


def test_create_invalid_config(engine, tmp_path):
    """Create with an invalid config path fails before touching state."""
    with pytest.raises(SandboxError, match="config not found"):
        engine.create(tmp_path / "nonexistent" / "config.json")


def _second_project(tmp_path, directory="proj2"):
    project = tmp_path / directory
    (project / ".sandbox").mkdir(parents=True)
    config = project / ".sandbox" / "config.json"
    config.write_text(json.dumps({
        "mounts": [{"source": str(project), "target": "repo"}],
        "shell": "cmd", "network": "none",
    }))
    return config


def test_a_colliding_name_is_refused_with_a_suggestion(
    engine, config_path, tmp_path
):
    """Refused rather than resolved: the name becomes an account, a
    profile and a set of ACLs, so one is never allocated that the user
    did not choose."""
    with mock.patch("sbx.engine.run_elevated", side_effect=_elevated()):
        engine.create(config_path, name="dupe")

        with pytest.raises(NameCollision) as caught:
            engine.create(_second_project(tmp_path), name="dupe")

    assert caught.value.name == "dupe"
    assert caught.value.used_by == config_path.parent.parent
    assert caught.value.suggestion == "dupe2"


def test_a_colliding_name_is_compared_case_insensitively(
    engine, config_path, tmp_path
):
    """Dupe and dupe would be the same Windows account."""
    with mock.patch("sbx.engine.run_elevated", side_effect=_elevated()):
        engine.create(config_path, name="dupe")

        with pytest.raises(NameCollision):
            engine.create(_second_project(tmp_path), name="Dupe")


def test_the_suggestion_skips_names_already_taken(engine, tmp_path):
    """The first free n, not merely the second name."""
    for i, directory in enumerate(("alpha", "alpha2", "alpha3")):
        with mock.patch("sbx.engine.run_elevated", side_effect=_elevated()):
            engine.create(
                _second_project(tmp_path, directory),
                name=("alpha" if i == 0 else directory),
            )

    assert engine.suggest_name(tmp_path, "alpha") == "alpha4"


def test_the_suggestion_shortens_the_base_to_stay_within_the_limit(
    engine, tmp_path
):
    assert engine.suggest_name(tmp_path, "windows-agen") == "windows-age2"


def test_a_failed_mount_takes_the_account_back_out(engine, config_path):
    """Otherwise the account outlives the failed create, and the next one
    has to reclaim it."""
    calls = []

    def run(operation, args=None):
        calls.append(operation)
        if operation == "create_account":
            return {"account": "sbx-test"}
        if operation == "create_mounts":
            raise SandboxError("bind link refused")
        return {"ok": True}

    with mock.patch("sbx.engine.run_elevated", side_effect=run):
        with pytest.raises(SandboxError, match="bind link refused"):
            engine.create(config_path, name="rollback")

    assert calls == ["create_account", "create_mounts", "delete_account"]
    assert engine.store.list() == []


def test_a_leftover_account_is_reclaimed_mounts_first(engine, config_path):
    """The ordering is the whole guard.

    DeleteProfileW deletes the profile directory recursively, and a
    leftover sandbox's bind links are still mapped inside it — so
    deleting the account before its mounts would follow those links
    straight into the backing files.
    """
    calls = []

    def run(operation, args=None):
        calls.append(operation)
        return {"account": "sbx-test"} if operation == "create_account" else {}

    with mock.patch("sbx.engine.account_exists", return_value=True):
        with mock.patch("sbx.engine.run_elevated", side_effect=run):
            engine.create(config_path, name="reclaim")

    assert calls[:2] == ["destroy_mounts", "delete_account"], calls
    assert calls[2] == "create_account", calls


def test_destroy_removes_the_mounts_then_the_account(engine, config_path,
                                                     tmp_project):
    calls = []

    def run(operation, args=None):
        calls.append(operation)
        return {"account": "sbx-test"} if operation == "create_account" else {}

    with mock.patch("sbx.engine.run_elevated", side_effect=run):
        engine.create(config_path)
        calls.clear()
        engine.destroy(tmp_project)

    # Mounts first: their ACEs name the account, and the bind links live
    # in the profile the account deletion takes away.
    assert calls == ["destroy_mounts", "delete_account"]
    assert engine.store.get(tmp_project) is None


def test_start_missing_shell(engine, config_path, tmp_project):

    """Test 61: Start with missing shell refuses with message."""
    config_path.write_text(json.dumps({
        "mounts": [{"source": str(tmp_project), "target": "repo"}],
        "shell": "pwsh",
        "network": "none",
    }))

    with mock.patch("sbx.engine.run_elevated", side_effect=_elevated()):
        engine.create(config_path)

    with mock.patch("sbx.process.resolve_shell", side_effect=SandboxError("shell not found: pwsh")):
        with pytest.raises(SandboxError, match="shell not found"):
            engine.start(tmp_project)


def test_destroy_running_sandbox(engine, config_path, tmp_project):
    """Test 62: Destroy a running sandbox stops it first."""
    with mock.patch("sbx.engine.run_elevated", side_effect=_elevated()):
        engine.create(config_path)

    engine.store.update(tmp_project, state=SandboxState.running, pids=[9999])

    # destroy checks the Job Object rather than the stored state, so the
    # sandbox has to look genuinely alive for it to stop anything.
    with mock.patch.object(engine, "stop") as mock_stop:
        with mock.patch("sbx.engine.run_elevated", side_effect=_elevated()):
            with mock.patch("sbx.engine.sandbox_is_running", return_value=True):
                engine.destroy(tmp_project)

    mock_stop.assert_called_once()
    assert engine.store.get(tmp_project) is None


def test_list_sandboxes(engine, config_path, tmp_project, tmp_path):
    """Test 63: List returns all sandboxes with correct states."""
    with mock.patch("sbx.engine.run_elevated", side_effect=_elevated()):
        engine.create(config_path, name="sb1")

    records = engine.list()
    assert len(records) == 1
    assert records[0].name == "sb1"
    assert records[0].state == SandboxState.created


def test_status_running(engine, config_path, tmp_project):
    """Test 64: Status on a running sandbox includes live PIDs."""
    with mock.patch("sbx.engine.run_elevated", side_effect=_elevated()):
        engine.create(config_path)

    engine.store.update(tmp_project, state=SandboxState.running, pids=[1234, 5678])

    # status checks the Job Object rather than trusting the store, since a
    # sandbox can end without the engine hearing about it.
    with mock.patch("sbx.engine.sandbox_is_running", return_value=True):
        info = engine.status(tmp_project)
    assert info["state"] == "running"
    assert info["pids"] == [1234, 5678]


def test_install_installs_the_wfp_rules(engine, monkeypatch):
    """Layer 1 of the network design only exists once install puts it
    there, and it is install rather than create: the rules are scoped to
    the group and identical for every sandbox."""
    monkeypatch.setattr("sbx.network.proxy_port", lambda: 8899)
    monkeypatch.setattr("sbx.network.port_is_free", lambda port: True)
    calls = []

    def run(operation, args=None):
        calls.append((operation, args))
        return {}

    with mock.patch("sbx.engine.run_elevated", side_effect=run):
        result = engine.install()

    assert calls == [("install_infrastructure", {"proxy_port": 8899})]
    assert result["proxy_port"] == 8899


def test_install_refuses_a_port_already_in_use(engine, monkeypatch):
    """Rather than quietly choosing another: the port is baked into a
    firewall rule, so a different one would leave every sandbox blocked
    with the rule still reading correctly."""
    monkeypatch.setattr("sbx.network.proxy_port", lambda: 8899)
    monkeypatch.setattr("sbx.network.port_is_free", lambda port: False)

    with mock.patch("sbx.engine.run_elevated") as elevated:
        with pytest.raises(SandboxError, match="already in use"):
            engine.install()

    assert elevated.call_count == 0, "it installed rules against a dead port"


def test_install_records_an_overridden_port(engine, monkeypatch):
    recorded = []
    monkeypatch.setattr("sbx.network.set_proxy_port", recorded.append)
    monkeypatch.setattr("sbx.network.proxy_port", lambda: 9100)
    monkeypatch.setattr("sbx.network.port_is_free", lambda port: True)

    with mock.patch("sbx.engine.run_elevated", return_value={}):
        result = engine.install(9100)

    assert recorded == [9100]
    assert result["proxy_port"] == 9100


def test_install_warns_missing_shells(engine, monkeypatch):
    """Install reports warnings for shells not found.

    The port is stubbed so this stays a test about shells: otherwise it
    fails on any machine already using the default port.
    """
    monkeypatch.setattr("sbx.network.port_is_free", lambda port: True)
    with mock.patch("sbx.engine.run_elevated", side_effect=_elevated()):
        with mock.patch("shutil.which", return_value=None):
            result = engine.install()

    assert len(result["warnings"]) > 0
    assert any("shell not found" in w for w in result["warnings"])


@pytest.mark.integration
def test_interactive_shell(tmp_path, sandbox_account):
    """Engine.start returns a handle providing an interactive shell.

    The record is written straight to the store rather than going through
    `create`: the account already exists (the fixture made it), and what
    this checks is `start`, not mount setup.
    """
    from sbx import identity, winapi
    from sbx.process import stop_sandbox

    project = (tmp_path / "itest").resolve()
    (project / ".sandbox").mkdir(parents=True)
    config_file = project / ".sandbox" / "config.json"
    config_file.write_text(json.dumps({
        "mounts": [{"source": str(project), "target": "repo"}],
        "shell": "cmd",
        "network": "none",
    }))

    store = Store(tmp_path / "store.json")
    store.add(SandboxRecord(
        project_path=project,
        name=sandbox_account,
        state=SandboxState.created,
        account=identity.account_name(sandbox_account),
        config_path=config_file,
        pids=[],
        job_handle=None,
        created_at=datetime.now(),
    ))
    engine = Engine(store=store)

    handle = engine.start(project)
    try:
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline:
            if winapi.peek_pipe(handle.pipe_out) > 0:
                winapi.read_file(
                    handle.pipe_out, winapi.peek_pipe(handle.pipe_out)
                )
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
        stop_sandbox(sandbox_account)
        winapi.wait_for_process(handle.runner_process)
        handle.close()
