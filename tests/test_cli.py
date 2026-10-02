import json
import os
import time
from datetime import datetime
from pathlib import Path
from unittest import mock

import pytest
from click.testing import CliRunner

from sbx.cli import main
from sbx.engine import Engine
from sbx.errors import SandboxError
from sbx.store import SandboxRecord, SandboxState


@pytest.fixture
def runner():
    return CliRunner()


def test_subcommands_exist(runner):
    """Test 66: Each subcommand maps to correct engine method, returns exit 0."""
    result = runner.invoke(main, ["--help"])
    assert result.exit_code == 0
    for cmd in ("install", "init", "register", "start", "stop",
                "unregister", "uninstall", "list", "status"):
        assert cmd in result.output


def test_init_success(runner, tmp_path):
    """Test 66 (init): init calls engine.init and returns exit 0."""
    project = tmp_path / "proj"
    project.mkdir()
    result = runner.invoke(main, ["init", str(project)])
    assert result.exit_code == 0
    assert "config created" in result.output


def test_list_empty(runner, tmp_path):
    """Test 66 (list): list with no sandboxes returns exit 0."""
    store_path = str(tmp_path / "empty-store.json")
    with mock.patch("sbx.engine.Store", lambda: __import__("sbx.store", fromlist=["Store"]).Store(Path(store_path))):
        result = runner.invoke(main, ["list"])
    assert result.exit_code == 0
    assert "no sandboxes" in result.output


def test_engine_error_returns_nonzero(runner, tmp_path):
    """Test 67: Engine error → non-zero exit code and human-readable stderr."""
    result = runner.invoke(main, ["register", str(tmp_path / "nope.json")])
    assert result.exit_code != 0


@pytest.mark.integration
def test_e2e_cli_lifecycle(tmp_path):
    """Test 72: end-to-end CLI lifecycle — init, register, start (send
    command, read output), stop, unregister.  Exercises the same flow a
    user hits manually."""
    from sbx import winapi
    from sbx.elevation import run_elevated
    from sbx.store import Store

    # A real account (and the group's runner grants); register's own
    # elevated mount step stays mocked.
    try:
        account = run_elevated("setup_test_env", {"sandbox_name": "e2e-proj"})
    except Exception as e:
        pytest.skip(f"cannot set up test environment: {e}")
    request_cleanup = lambda: run_elevated("unregister_sandbox", {
        "sandbox_name": "e2e-proj", "account": account["account"],
        "workspace_root": account["profile_path"]})

    project = (tmp_path / "e2e-proj").resolve()
    project.mkdir()
    store_file = tmp_path / "e2e-store.json"

    runner = CliRunner()

    with mock.patch("sbx.store._default_store_path", return_value=store_file):
        # init — scaffolds default config (shell=git-bash)
        res = runner.invoke(main, ["init", str(project)])
        assert res.exit_code == 0, res.output
        config_file = project / ".sandbox" / "config.json"
        assert config_file.exists()

        # rewrite shell to cmd for this test — git-bash path is
        # covered by test 71, and cmd avoids needing git installed
        config_file.write_text(json.dumps({
            "mounts": [{"source": str(project), "target": "repo"}],
            "shell": "cmd",
            "network": "none",
        }))

        # register (elevated step mocked: the account already exists)
        with mock.patch("sbx.engine.run_elevated", return_value=account):
            res = runner.invoke(main, ["register", str(project)])
        assert res.exit_code == 0, res.output

        # start via engine API (CLI start blocks in _interactive_session)
        engine = Engine(store=Store(store_file))
        handle = engine.run_session(engine.prepare_start(project))
        try:
            deadline = time.monotonic() + 5
            while time.monotonic() < deadline:
                if winapi.peek_pipe(handle.pipe_out) > 0:
                    winapi.read_file(
                        handle.pipe_out, winapi.peek_pipe(handle.pipe_out),
                    )
                    break
                time.sleep(0.2)

            winapi.write_file(handle.pipe_in, b"echo E2E_OK\r\n")

            output = b""
            deadline = time.monotonic() + 5
            while time.monotonic() < deadline:
                avail = winapi.peek_pipe(handle.pipe_out)
                if avail > 0:
                    output += winapi.read_file(handle.pipe_out, avail)
                    if b"E2E_OK" in output:
                        break
                time.sleep(0.2)

            assert b"E2E_OK" in output
        finally:
            handle.close()

        # stop
        res = runner.invoke(main, ["stop", str(project)])
        assert res.exit_code == 0, res.output

        # verify store shows stopped state
        rec = Store(store_file).get(project)
        assert rec.state == SandboxState.stopped

        # unregister (elevated step mocked; the account goes in cleanup)
        with mock.patch("sbx.engine.run_elevated", return_value={}):
            res = runner.invoke(main, ["unregister", str(project)])
        assert res.exit_code == 0, res.output

        # verify sandbox removed from store
        assert Store(store_file).get(project) is None
    request_cleanup()


@pytest.fixture
def piped_sandbox(tmp_path):
    """A registered cmd sandbox whose store and credentials live under a
    temp LOCALAPPDATA, so a `python -m sbx start` subprocess can find it."""
    from sbx.elevation import run_elevated
    from sbx.store import Store

    project_dir = str(Path(__file__).parent.parent)
    # Not under tmp_path: pytest makes it owner-only (OWNER RIGHTS), and the
    # credentials file the elevated helper writes is owned by Administrators —
    # unreadable to us there. A plain mkdir inherits the user's full access.
    import shutil, tempfile
    appdata = Path(tempfile.gettempdir()) / f"sbx-piped-{os.getpid()}"
    shutil.rmtree(appdata, ignore_errors=True)
    creds = appdata / "sbx" / "credentials.json"
    creds.parent.mkdir(parents=True)
    name = f"piped-{os.getpid() % 100000}"
    try:
        account = run_elevated("setup_test_env", {
            "sandbox_name": name, "credentials_path": str(creds),
        })
    except Exception as e:
        pytest.skip(f"cannot set up test environment: {e}")

    project = (tmp_path / "piped").resolve()
    (project / ".sandbox").mkdir(parents=True)
    config_file = project / ".sandbox" / "config.json"
    config_file.write_text(json.dumps({
        "mounts": [{"source": str(project), "target": "repo"}],
        "shell": "cmd",
        "network": "none",
    }))
    engine = Engine(store=Store(appdata / "sbx" / "sandboxes.json"))
    with mock.patch("sbx.engine.run_elevated", return_value=account):
        engine.register(project, name=name)

    env = dict(os.environ, LOCALAPPDATA=str(appdata), PYTHONPATH=project_dir)
    yield project, env
    try:
        engine.stop(name)
    except Exception:
        pass
    run_elevated("unregister_sandbox", {
        "sandbox_name": name, "account": account["account"],
        "workspace_root": account["profile_path"], "credentials_path": str(creds)})
    shutil.rmtree(appdata, ignore_errors=True)


def _sbx_start(project, env, script: bytes):
    import subprocess
    import sys
    return subprocess.run(
        [sys.executable, "-m", "sbx", "start", str(project)],
        input=script, capture_output=True, env=env, timeout=60,
    )


@pytest.mark.integration
def test_start_piped_stdin_exit(piped_sandbox):
    """Test 73: piped stdin is relayed to the shell; `exit N` ends the
    session and becomes the CLI's exit code."""
    project, env = piped_sandbox
    res = _sbx_start(project, env, b"echo PIPED_OK\nexit 7\n")
    assert b"PIPED_OK" in res.stdout, res.stderr
    assert res.returncode == 7, res.stderr


@pytest.mark.integration
def test_start_piped_stdin_eof(piped_sandbox):
    """Test 73: stdin EOF without `exit` ends the session too."""
    project, env = piped_sandbox
    res = _sbx_start(project, env, b"echo EOF_OK\n")
    assert b"EOF_OK" in res.stdout, res.stderr
    assert res.returncode == 0, res.stderr


def test_engine_error_is_one_line(runner, tmp_path):
    """Test 67: an engine error prints one line on stderr — no traceback."""
    with mock.patch("sbx.engine.Store", lambda: __import__("sbx.store", fromlist=["Store"]).Store(tmp_path / "s.json")):
        result = runner.invoke(main, ["status", "no-such-sandbox"])
    assert result.exit_code == 1
    assert "Traceback" not in result.output
    assert result.output.strip().startswith("error:"), result.output
    assert result.exception is None or isinstance(result.exception, SystemExit)


def test_start_reports_runner_failure(runner):
    """Test 108: sbx start turns the runner's failure code into one line."""
    from sbx.process import RUNNER_FAILED

    engine = _start_engine()
    with mock.patch("sbx.cli.Engine", return_value=engine), \
         mock.patch("sbx.cli._open_console", return_value=None), \
         mock.patch("sbx.cli._session", return_value=RUNNER_FAILED):
        result = runner.invoke(main, ["start", "whatever"])
    assert result.exit_code == 1
    assert "Traceback" not in result.output
    assert result.output.strip().startswith("error:")
    assert "sbx-runner.log" in result.output


def test_register_file_argument_is_one_line_error(runner, tmp_path):
    """Test 109: `sbx register <file>` → one-line error naming --config."""
    f = tmp_path / "config.json"
    f.write_text("{}")
    result = runner.invoke(main, ["register", str(f)])
    assert result.exit_code == 1
    assert result.output.strip().startswith("error:")
    assert "--config" in result.output


def _start_engine(attaching=False):
    engine = mock.MagicMock()
    engine.prepare_start.return_value.attaching = attaching
    engine.prepare_start.return_value.record.name = "sb"
    engine.run_session.return_value.session = "abc"
    return engine


def test_start_attach_notice(runner):
    """Test 134 / E6: attaching → notice on stderr, 1 s wait, then run_session."""
    engine = _start_engine(attaching=True)
    events = []
    engine.run_session.side_effect = lambda *a, **kw: events.append("run") or mock.MagicMock()
    with mock.patch("sbx.cli.Engine", return_value=engine), \
         mock.patch("sbx.cli._open_console", return_value=None), \
         mock.patch("sbx.cli._session", return_value=0), \
         mock.patch("sbx.cli.time.sleep", side_effect=lambda s: events.append(("sleep", s))):
        result = runner.invoke(main, ["start", "whatever"])
    assert "sandbox already running. attaching to it.." in result.output
    assert events == [("sleep", 1), "run"]


def test_start_no_notice_when_not_attaching(runner):
    """E6: a fresh start prints no attach notice."""
    engine = _start_engine(attaching=False)
    with mock.patch("sbx.cli.Engine", return_value=engine), \
         mock.patch("sbx.cli._open_console", return_value=None), \
         mock.patch("sbx.cli._session", return_value=3), \
         mock.patch("sbx.cli.time.sleep") as sleep:
        result = runner.invoke(main, ["start", "whatever"])
    assert "attaching" not in result.output
    sleep.assert_not_called()
    assert result.exit_code == 3


def test_start_ends_its_own_session(runner):
    """sbx start reports only its own session as ended."""
    engine = _start_engine()
    with mock.patch("sbx.cli.Engine", return_value=engine), \
         mock.patch("sbx.cli._open_console", return_value=None), \
         mock.patch("sbx.cli._session", return_value=0):
        runner.invoke(main, ["start", "whatever"])
    engine.session_ended.assert_called_once_with("sb", "abc")


def test_bare_sbx_without_terminal_prints_help(runner):
    """E7: no subcommand, stdin/stdout not a terminal → help, exit 0, no TUI."""
    with mock.patch("sbx.tui.run_tui") as run_tui:
        result = runner.invoke(main, [])
    assert result.exit_code == 0
    assert "Usage:" in result.output and "register" in result.output
    run_tui.assert_not_called()


def test_bare_sbx_on_terminal_runs_tui(runner):
    """E7: no subcommand on a terminal → the TUI, with the CLI's engine."""
    with mock.patch("sbx.cli._is_terminal", return_value=True), \
         mock.patch("sbx.tui.run_tui") as run_tui:
        result = runner.invoke(main, [])
    assert result.exit_code == 0, result.output
    run_tui.assert_called_once()
    assert isinstance(run_tui.call_args.args[0], Engine)


def test_console_input_pump_stops_on_flag(monkeypatch):
    """E8: with no input arriving, the pump returns once its stop flag is set."""
    import threading
    from sbx import cli

    stop = threading.Event()
    waits = []
    def wait(handle, ms):
        waits.append(ms)
        if len(waits) == 3:
            stop.set()
        return False
    monkeypatch.setattr("sbx.winapi.wait_signaled", wait)
    monkeypatch.setattr("sbx.winapi.read_console_input",
                        lambda h: pytest.fail("read without pending input"))
    t = threading.Thread(target=cli._pump_console_input,
                         args=(mock.MagicMock(), 1, 2, stop))
    t.start()
    t.join(2)
    assert not t.is_alive()
    assert len(waits) == 3


def test_attach_session_sends_type_ahead_first(monkeypatch):
    """E9: type-ahead bytes reach the session's input before any relaying."""
    from sbx import cli

    events = []
    engine = _start_engine()
    handle = engine.run_session.return_value
    handle.pipe_in = 42
    monkeypatch.setattr("sbx.cli._open_console", lambda: None)
    monkeypatch.setattr("sbx.winapi.write_file",
                        lambda h, data: events.append(("write", h, data)))
    monkeypatch.setattr("sbx.cli._session",
                        lambda handle, console: events.append("relay") or 0)
    assert cli.attach_session(engine, engine.prepare_start.return_value, b"ls\r") == 0
    assert events == [("write", 42, b"ls\r"), "relay"]
