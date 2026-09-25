import os
import time
import uuid
from pathlib import Path

import pytest

from sbx import winapi
from sbx.config import NetworkPreset
from sbx.identity import generate_sid, get_credentials
from sbx.process import (
    StartHandle,
    start_sandbox,
    stop_job,
)


@pytest.fixture(scope="module")
def credentials_path():
    import sys
    import tempfile

    creds_dir = Path(tempfile.gettempdir()) / "sbx-test"
    creds_dir.mkdir(exist_ok=True)
    creds = creds_dir / "credentials.json"

    python_dir = str(Path(sys.executable).parent)
    project_dir = str(Path(__file__).parent.parent)

    try:
        from sbx.elevation import run_elevated
        from sbx.identity import store_credentials, SANDBOX_USER

        result = run_elevated("setup_test_env", {
            "grant_paths": [python_dir, project_dir],
        })
        store_credentials(SANDBOX_USER, result["password"], creds)
    except Exception:
        pytest.skip("cannot set up test environment (UAC denied)")

    return creds


@pytest.fixture()
def sandbox_name():
    return f"test-{uuid.uuid4().hex[:8]}"


@pytest.fixture()
def sandbox_sid():
    return generate_sid()


def _start(sandbox_name, sandbox_sid, credentials_path, shell="cmd.exe",
           network_preset=NetworkPreset.none, proxy_port=None):
    return start_sandbox(
        sandbox_name, sandbox_sid, shell,
        network_preset=network_preset,
        proxy_port=proxy_port,
        credentials_path=credentials_path,
    )


def _read_output(handle: StartHandle, timeout: float = 5.0) -> bytes:
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        avail = winapi.peek_pipe(handle.pipe_out)
        if avail > 0:
            return winapi.read_file(handle.pipe_out, avail)
        time.sleep(0.2)
    return b""


def _send_command(handle: StartHandle, cmd: str) -> None:
    winapi.write_file(handle.pipe_in, (cmd + "\r\n").encode("utf-8"))


@pytest.mark.integration
def test_runner_launches_as_sbx_user(
    sandbox_name, sandbox_sid, credentials_path
):
    handle = _start(sandbox_name, sandbox_sid, credentials_path)
    try:
        _read_output(handle, timeout=5)
        _send_command(handle, "echo %username%")
        output = _read_output(handle, timeout=5)
        assert b"sbx-user" in output.lower()
    finally:
        stop_job(handle.job_name)
        winapi.wait_for_process(handle.runner_process)
        handle.close()


@pytest.mark.integration
def test_named_job_object(sandbox_name, sandbox_sid, credentials_path):
    handle = _start(sandbox_name, sandbox_sid, credentials_path)
    try:
        time.sleep(2)
        job_name = handle.job_name
        job = winapi.open_job_object(
            job_name,
            winapi.JOB_OBJECT_QUERY | winapi.JOB_OBJECT_TERMINATE,
        )
        winapi.close_handle(job)
    finally:
        stop_job(handle.job_name)
        winapi.wait_for_process(handle.runner_process)
        handle.close()


@pytest.mark.integration
def test_shell_inherits_job_object(
    sandbox_name, sandbox_sid, credentials_path
):
    handle = _start(sandbox_name, sandbox_sid, credentials_path)
    try:
        _read_output(handle, timeout=5)
        _send_command(handle, "echo JOB_CHECK_MARKER")
        output = _read_output(handle, timeout=5)
        assert b"JOB_CHECK_MARKER" in output

        job_name = handle.job_name
        job = winapi.open_job_object(
            job_name,
            winapi.JOB_OBJECT_QUERY | winapi.JOB_OBJECT_TERMINATE,
        )
        try:
            pids = _get_job_pids(job)
            assert len(pids) > 0
        finally:
            winapi.close_handle(job)
    finally:
        stop_job(handle.job_name)
        winapi.wait_for_process(handle.runner_process)
        handle.close()


@pytest.mark.integration
def test_child_inherits_job_object(
    sandbox_name, sandbox_sid, credentials_path
):
    handle = _start(sandbox_name, sandbox_sid, credentials_path)
    try:
        _read_output(handle, timeout=5)
        _send_command(handle, "cmd /c echo CHILD_MARKER")
        output = _read_output(handle, timeout=5)
        assert b"CHILD_MARKER" in output

        job_name = handle.job_name
        job = winapi.open_job_object(
            job_name,
            winapi.JOB_OBJECT_QUERY | winapi.JOB_OBJECT_TERMINATE,
        )
        try:
            pids = _get_job_pids(job)
            assert len(pids) >= 1
        finally:
            winapi.close_handle(job)
    finally:
        stop_job(handle.job_name)
        winapi.wait_for_process(handle.runner_process)
        handle.close()


@pytest.mark.integration
def test_conpty_relay(sandbox_name, sandbox_sid, credentials_path):
    handle = _start(sandbox_name, sandbox_sid, credentials_path)
    try:
        _read_output(handle, timeout=5)
        _send_command(handle, "echo RELAY_TEST_OUTPUT")
        output = _read_output(handle, timeout=5)
        assert b"RELAY_TEST_OUTPUT" in output
    finally:
        stop_job(handle.job_name)
        winapi.wait_for_process(handle.runner_process)
        handle.close()


@pytest.mark.integration
def test_stop_terminates_job(sandbox_name, sandbox_sid, credentials_path):
    handle = _start(sandbox_name, sandbox_sid, credentials_path)
    _read_output(handle, timeout=5)

    stop_job(handle.job_name)
    exit_code = winapi.wait_for_process(handle.runner_process)
    handle.close()

    with pytest.raises(OSError):
        winapi.open_job_object(
            handle.job_name, winapi.JOB_OBJECT_QUERY,
        )


@pytest.mark.integration
def test_two_sessions_of_one_sandbox(sandbox_name, sandbox_sid, credentials_path):
    """Test 126: two sessions → two Job Objects and pipe pairs, no clash;
    closing one leaves the other's shell running."""
    first = _start(sandbox_name, sandbox_sid, credentials_path)
    second = _start(sandbox_name, sandbox_sid, credentials_path)
    try:
        assert first.job_name != second.job_name
        assert first.session != second.session
        _read_output(first, timeout=5)
        _read_output(second, timeout=5)

        stop_job(first.job_name)
        winapi.wait_for_process(first.runner_process)

        _send_command(second, "echo SECOND_ALIVE")
        output = b""
        deadline = time.monotonic() + 5
        while b"SECOND_ALIVE" not in output and time.monotonic() < deadline:
            output += _read_output(second, timeout=1)
        assert b"SECOND_ALIVE" in output
    finally:
        for handle in (first, second):
            try:
                stop_job(handle.job_name)
            except Exception:
                pass
            winapi.wait_for_process(handle.runner_process)
            handle.close()


@pytest.mark.integration
def test_https_proxy_set(sandbox_name, sandbox_sid, credentials_path):
    handle = _start(
        sandbox_name, sandbox_sid, credentials_path,
        network_preset=NetworkPreset.claude_api_only,
        proxy_port=8080,
    )
    try:
        _read_output(handle, timeout=5)
        _send_command(handle, "echo %HTTPS_PROXY%")
        output = _read_output(handle, timeout=5)
        assert b"http://127.0.0.1:8080" in output
    finally:
        stop_job(handle.job_name)
        winapi.wait_for_process(handle.runner_process)
        handle.close()


@pytest.mark.integration
def test_https_proxy_not_set(sandbox_name, sandbox_sid, credentials_path):
    handle = _start(
        sandbox_name, sandbox_sid, credentials_path,
        network_preset=NetworkPreset.none,
    )
    try:
        _read_output(handle, timeout=5)
        _send_command(handle, "echo [%HTTPS_PROXY%]")
        output = _read_output(handle, timeout=5)
        assert b"[%HTTPS_PROXY%]" in output
    finally:
        stop_job(handle.job_name)
        winapi.wait_for_process(handle.runner_process)
        handle.close()


@pytest.mark.integration
def test_git_bash_under_restricted_token(
    sandbox_name, sandbox_sid, credentials_path
):
    """Test 69: git-bash (default shell) starts under a restricted token.
    Cygwin/MSYS2 shells query their own token and create signal pipes
    during init — both fail if the token DACLs don't include the
    restricted SIDs."""
    git_bash = r"C:\Program Files\Git\bin\bash.exe"
    if not os.path.isfile(git_bash):
        pytest.skip("git-bash not installed")

    handle = _start(sandbox_name, sandbox_sid, credentials_path, shell=git_bash)
    try:
        _read_output(handle, timeout=8)
        _send_command(handle, "echo GIT_BASH_OK")
        output = _read_output(handle, timeout=8)
        assert b"GIT_BASH_OK" in output, output
    finally:
        stop_job(handle.job_name)
        winapi.wait_for_process(handle.runner_process)
        handle.close()


@pytest.mark.integration
def test_git_bash_via_shell_kind(
    sandbox_name, sandbox_sid, credentials_path
):
    """Test 71: git-bash via ShellKind.git_bash through start_sandbox.
    The process is created suspended, assigned to the Job Object, then
    resumed — eliminating the race with Cygwin's own job creation."""
    from sbx.config import ShellKind
    from sbx.process import resolve_shell

    try:
        shell_path = resolve_shell(ShellKind.git_bash)
    except Exception:
        pytest.skip("git-bash not installed")

    handle = _start(sandbox_name, sandbox_sid, credentials_path, shell=shell_path)
    try:
        _read_output(handle, timeout=8)
        _send_command(handle, "echo SHELL_KIND_OK")
        output = _read_output(handle, timeout=8)
        assert b"SHELL_KIND_OK" in output

        job = winapi.open_job_object(
            handle.job_name, winapi.JOB_OBJECT_QUERY,
        )
        try:
            pids = _get_job_pids(job)
            assert len(pids) > 0
        finally:
            winapi.close_handle(job)
    finally:
        stop_job(handle.job_name)
        winapi.wait_for_process(handle.runner_process)
        handle.close()


@pytest.mark.integration
def test_runner_failure_code(sandbox_name, sandbox_sid, credentials_path, tmp_path):
    """Test 108: a runner that fails before the shell runs exits with its
    own failure code — here the shell is a file sbx-user can't read."""
    import shutil
    from sbx.process import RUNNER_FAILED

    shell = tmp_path / "cmd.exe"
    shutil.copy(r"C:\Windows\System32\cmd.exe", shell)
    handle = _start(sandbox_name, sandbox_sid, credentials_path, shell=str(shell))
    try:
        assert winapi.wait_for_process(handle.runner_process, 30_000) == RUNNER_FAILED
    finally:
        handle.close()


@pytest.mark.integration
def test_default_credentials_path(sandbox_name, sandbox_sid):
    """Test 70: start_sandbox works with the default credentials path.
    All other tests pass an explicit credentials_path, sidestepping the
    path a real user hits via 'sbx install' → 'sbx start'.  This test
    stores creds at the default path and starts without passing one."""
    import sys
    from sbx.elevation import run_elevated
    from sbx.identity import store_credentials, SANDBOX_USER

    python_dir = str(Path(sys.executable).parent)
    project_dir = str(Path(__file__).parent.parent)

    try:
        result = run_elevated("setup_test_env", {
            "grant_paths": [python_dir, project_dir],
        })
    except Exception:
        pytest.skip("cannot set up test environment (UAC denied)")

    store_credentials(SANDBOX_USER, result["password"])

    handle = start_sandbox(
        sandbox_name, sandbox_sid, "cmd.exe",
    )
    try:
        _read_output(handle, timeout=5)
        _send_command(handle, "echo DEFAULT_CREDS_OK")
        output = _read_output(handle, timeout=5)
        assert b"DEFAULT_CREDS_OK" in output
    finally:
        stop_job(handle.job_name)
        winapi.wait_for_process(handle.runner_process)
        handle.close()


# Helpers

def _get_job_pids(job: int) -> list[int]:
    import ctypes
    from ctypes import wintypes

    JobObjectBasicProcessIdList = 3

    class JOBOBJECT_BASIC_PROCESS_ID_LIST(ctypes.Structure):
        _fields_ = [
            ("NumberOfAssignedProcesses", wintypes.DWORD),
            ("NumberOfProcessIdsInList", wintypes.DWORD),
            ("ProcessIdList", ctypes.c_size_t * 128),
        ]

    info = JOBOBJECT_BASIC_PROCESS_ID_LIST()
    info.NumberOfAssignedProcesses = 128
    ret_len = wintypes.DWORD()
    ok = winapi.kernel32.QueryInformationJobObject(
        job, JobObjectBasicProcessIdList,
        ctypes.byref(info), ctypes.sizeof(info),
        ctypes.byref(ret_len),
    )
    if not ok:
        raise ctypes.WinError(ctypes.get_last_error())
    return [info.ProcessIdList[i] for i in range(info.NumberOfProcessIdsInList)]


