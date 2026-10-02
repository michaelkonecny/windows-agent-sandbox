import os
import time
import uuid
from pathlib import Path

import pytest

from sbx import winapi
from sbx.config import NetworkPreset
from sbx.process import (
    StartHandle,
    start_sandbox,
    stop_job,
)


_ENV: dict = {}


@pytest.fixture(scope="module")
def credentials_path():
    """A throwaway sandbox account (sbx-itest-proc) with its credentials in a
    temp file; deleted when the module is done."""
    import tempfile
    from sbx.elevation import run_elevated

    creds = Path(tempfile.gettempdir()) / "sbx-test" / "credentials.json"
    creds.parent.mkdir(exist_ok=True)
    try:
        result = run_elevated("setup_test_env", {
            "sandbox_name": "itest-proc", "credentials_path": str(creds),
        })
    except Exception as e:
        pytest.skip(f"cannot set up test environment: {e}")
    _ENV["account"] = result["account"]
    yield creds
    run_elevated("unregister_sandbox", {
        "sandbox_name": "itest-proc", "account": result["account"],
        "workspace_root": result["profile_path"], "credentials_path": str(creds),
    })


@pytest.fixture()
def account(credentials_path):
    return _ENV["account"]


@pytest.fixture()
def sandbox_name():
    return f"test-{uuid.uuid4().hex[:8]}"


def _start(sandbox_name, account, credentials_path, shell="cmd.exe",
           network_preset=NetworkPreset.none, proxy_port=None):
    return start_sandbox(
        sandbox_name, account, shell,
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


def _read_until(handle: StartHandle, needle: bytes, timeout: float) -> bytes:
    """Collect output until `needle` appears or the timeout. Pick a needle the
    echoed command line doesn't contain."""
    out = b""
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        avail = winapi.peek_pipe(handle.pipe_out)
        if avail > 0:
            out += winapi.read_file(handle.pipe_out, avail)
            if needle in out:
                return out
        time.sleep(0.2)
    return out


def _send_command(handle: StartHandle, cmd: str) -> None:
    winapi.write_file(handle.pipe_in, (cmd + "\r\n").encode("utf-8"))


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


@pytest.mark.integration
def test_runner_launches_as_sandbox_account(
    sandbox_name, account, credentials_path
):
    handle = _start(sandbox_name, account, credentials_path)
    try:
        _read_output(handle, timeout=5)
        _send_command(handle, "echo %username%")
        output = _read_output(handle, timeout=5)
        assert account.encode().lower() in output.lower()
    finally:
        stop_job(handle.job_name)
        winapi.wait_for_process(handle.runner_process)
        handle.close()


@pytest.mark.integration
def test_named_job_object(sandbox_name, account, credentials_path):
    handle = _start(sandbox_name, account, credentials_path)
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
    sandbox_name, account, credentials_path
):
    handle = _start(sandbox_name, account, credentials_path)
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
    sandbox_name, account, credentials_path
):
    handle = _start(sandbox_name, account, credentials_path)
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
def test_conpty_relay(sandbox_name, account, credentials_path):
    handle = _start(sandbox_name, account, credentials_path)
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
def test_stop_terminates_job(sandbox_name, account, credentials_path):
    handle = _start(sandbox_name, account, credentials_path)
    _read_output(handle, timeout=5)

    stop_job(handle.job_name)
    exit_code = winapi.wait_for_process(handle.runner_process)
    handle.close()

    with pytest.raises(OSError):
        winapi.open_job_object(
            handle.job_name, winapi.JOB_OBJECT_QUERY,
        )


@pytest.mark.integration
def test_two_sessions_of_one_sandbox(sandbox_name, account, credentials_path):
    """Test 126: two sessions → two Job Objects and pipe pairs, no clash;
    closing one leaves the other's shell running."""
    first = _start(sandbox_name, account, credentials_path)
    second = _start(sandbox_name, account, credentials_path)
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
def test_https_proxy_set(sandbox_name, account, credentials_path):
    handle = _start(
        sandbox_name, account, credentials_path,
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
def test_https_proxy_not_set(sandbox_name, account, credentials_path):
    handle = _start(
        sandbox_name, account, credentials_path,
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
def test_git_bash_under_sandbox_token(
    sandbox_name, account, credentials_path
):
    """Test 69: git-bash (default shell) starts under the sandbox token.
    Cygwin/MSYS2 shells query their own token and create signal pipes
    during init — both fail if the token DACLs shut the account out."""
    git_bash = r"C:\Program Files\Git\bin\bash.exe"
    if not os.path.isfile(git_bash):
        pytest.skip("git-bash not installed")

    handle = _start(sandbox_name, account, credentials_path, shell=git_bash)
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
    sandbox_name, account, credentials_path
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

    handle = _start(sandbox_name, account, credentials_path, shell=shell_path)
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
def test_runner_failure_code(sandbox_name, account, credentials_path, tmp_path):
    """Test 108: a runner that fails before the shell runs exits with its
    own failure code — here the shell is a file the sandbox account can't read."""
    import shutil
    from sbx.process import RUNNER_FAILED

    shell = tmp_path / "cmd.exe"
    shutil.copy(r"C:\Windows\System32\cmd.exe", shell)
    handle = _start(sandbox_name, account, credentials_path, shell=str(shell))
    try:
        assert winapi.wait_for_process(handle.runner_process, 30_000) == RUNNER_FAILED
    finally:
        handle.close()


@pytest.mark.integration
def test_default_credentials_path(sandbox_name):
    """Test 70: start_sandbox works with the default credentials path.
    All other tests pass an explicit credentials_path, sidestepping the
    path a real user hits via 'sbx register' → 'sbx start'."""
    from sbx.elevation import run_elevated

    try:
        result = run_elevated("setup_test_env", {"sandbox_name": "itest-dflt"})
    except Exception as e:
        pytest.skip(f"cannot set up test environment: {e}")
    try:
        handle = start_sandbox(sandbox_name, result["account"], "cmd.exe")
        try:
            _read_output(handle, timeout=5)
            _send_command(handle, "echo DEFAULT_CREDS_OK")
            output = _read_output(handle, timeout=5)
            assert b"DEFAULT_CREDS_OK" in output
        finally:
            stop_job(handle.job_name)
            winapi.wait_for_process(handle.runner_process)
            handle.close()
    finally:
        run_elevated("unregister_sandbox", {
            "sandbox_name": "itest-dflt", "account": result["account"],
            "workspace_root": result["profile_path"],
        })


SYSTEM_PROXY_PS = ("powershell -NoProfile -Command \"[System.Net.WebRequest]::GetSystemWebProxy()"
                   ".GetProxy('https://example.com').AbsoluteUri\"")


@pytest.mark.integration
@pytest.mark.parametrize("preset, port, expected", [
    (NetworkPreset.claude_api_only, 47480, b"http://127.0.0.1:47480/"),
    (NetworkPreset.none, None, b"https://example.com/"),
])
def test_runner_sets_account_windows_proxy(sandbox_name, account, credentials_path,
                                           preset, port, expected):
    """Test 146: the runner points the account's Windows proxy at sbx's proxy
    (direct for none) before the shell starts; the host user's own setting
    is unchanged."""
    host_before = winapi.get_wininet_proxy()
    handle = _start(sandbox_name, account, credentials_path,
                    network_preset=preset, proxy_port=port)
    try:
        _read_output(handle, timeout=5)
        _send_command(handle, SYSTEM_PROXY_PS)
        output = _read_until(handle, expected, timeout=20)
        assert expected in output, output
    finally:
        stop_job(handle.job_name)
        winapi.wait_for_process(handle.runner_process)
        handle.close()
    assert winapi.get_wininet_proxy() == host_before


@pytest.mark.integration
def test_runner_dying_before_connecting_fails_fast(sandbox_name, account, credentials_path,
                                                   monkeypatch):
    """A runner that exits before connecting its pipes fails the start
    promptly, naming its exit code — no wait for the connect timeout, no
    hang closing pipes with connects still pending."""
    from sbx import process
    from sbx.errors import ProcessError

    monkeypatch.setattr(process, "_runner_cmd", lambda *a, **kw: "cmd.exe /c exit 3")
    t0 = time.monotonic()
    with pytest.raises(ProcessError, match="exited with code 3"):
        _start(sandbox_name, account, credentials_path)
    assert time.monotonic() - t0 < 8
