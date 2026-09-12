"""Engine-level scenarios: start_sandbox directly, talking through the
StartHandle pipes.  No terminal, no CLI.

Scenarios come from specs/tests/integration.md.  `whoami` is the obvious
way to inspect a token and is not available here — DISABLE_MAX_PRIVILEGE
strips the privileges it needs — so these check what the token *does*.
That privileges really are stripped is asserted against the handle in
tests/test_tokens.py.
"""

import os
import time

import pytest

from jobs import job_pids
from sbx import identity, winapi
from sbx.config import NetworkPreset
from sbx.process import (
    StartHandle,
    sandbox_job_name,
    start_sandbox,
    stop_sandbox,
)

GIT_BASH = r"C:\Program Files\Git\bin\bash.exe"


def _start(name, shell="cmd.exe", network_preset=NetworkPreset.none,
           proxy_port=None):
    return start_sandbox(
        name, shell,
        network_preset=network_preset,
        proxy_port=proxy_port,
    )


def _read_output(handle: StartHandle, timeout: float = 5.0) -> bytes:
    """Drain whatever the shell has produced, up to `timeout`.

    Keeps reading rather than returning the first chunk: a pseudoconsole
    emits output in many small pieces, so one read easily comes back
    holding nothing but an escape sequence.
    """
    deadline = time.monotonic() + timeout
    buf = bytearray()
    while time.monotonic() < deadline:
        try:
            avail = winapi.peek_pipe(handle.pipe_out)
        except OSError:
            break
        if avail > 0:
            buf.extend(winapi.read_file(handle.pipe_out, avail))
        else:
            time.sleep(0.1)
    return bytes(buf)


def _read_until(
    handle: StartHandle, marker: bytes, timeout: float = 10.0
) -> bytes:
    """Accumulate output until `marker` shows up, or time runs out.

    Returns what arrived either way, so a failing assertion can show it.
    """
    deadline = time.monotonic() + timeout
    buf = bytearray()
    while time.monotonic() < deadline:
        try:
            avail = winapi.peek_pipe(handle.pipe_out)
        except OSError:
            break
        if avail > 0:
            buf.extend(winapi.read_file(handle.pipe_out, avail))
            if marker in buf:
                break
        else:
            time.sleep(0.1)
    return bytes(buf)


def _send_command(handle: StartHandle, cmd: str) -> None:
    winapi.write_file(handle.pipe_in, (cmd + "\r\n").encode("utf-8"))


def _finish(handle: StartHandle, name: str) -> None:
    stop_sandbox(name)
    winapi.wait_for_process(handle.runner_process)
    handle.close()


# ── Shell and runner ─────────────────────────────────────────


@pytest.mark.integration
def test_runner_launches_as_the_sandboxs_own_account(sandbox_account):
    """Each sandbox has its own account, so this is also what tells one
    sandbox's processes from another's."""
    handle = _start(sandbox_account)
    try:
        _read_output(handle, timeout=5)
        # A marker the prompt cannot contain: the prompt is the sandbox
        # home, which already carries the account name, so waiting for the
        # bare name would match before the command had even run.
        marker = b"SBXUSER=" + identity.account_name(sandbox_account).encode()
        _send_command(handle, "echo SBXUSER=%username%")
        output = _read_until(handle, marker)
        assert marker.lower() in output.lower(), output
    finally:
        _finish(handle, sandbox_account)


@pytest.mark.integration
def test_echo_roundtrip(sandbox_account):
    """Bytes written to the input pipe reach the shell and its output
    comes back on the output pipe."""
    handle = _start(sandbox_account)
    try:
        _read_output(handle, timeout=5)
        _send_command(handle, "echo RELAY_TEST_OUTPUT")
        output = _read_until(handle, b"RELAY_TEST_OUTPUT")
        assert b"RELAY_TEST_OUTPUT" in output, output
    finally:
        _finish(handle, sandbox_account)


@pytest.mark.integration
@pytest.mark.skipif(
    not os.path.isfile(GIT_BASH), reason="git-bash not installed"
)
def test_git_bash_starts_with_the_same_isolation_as_any_other_shell(
    sandbox_account,
):
    """The point of this one is that it is no longer a special case.

    Under the previous design Cygwin shells could not start at all with
    restricted SIDs, and the carve-out that let them start cost them
    their isolation.
    """
    handle = _start(sandbox_account, shell=GIT_BASH)
    try:
        _read_output(handle, timeout=8)
        _send_command(handle, "echo GIT_BASH_OK")
        assert b"GIT_BASH_OK" in _read_until(
            handle, b"GIT_BASH_OK", timeout=15
        )

        # Not the bare account name: bash's prompt already carries it.
        marker = b"SBXUSER=" + identity.account_name(sandbox_account).encode()
        _send_command(handle, "echo SBXUSER=$USERNAME")
        output = _read_until(handle, marker, timeout=15)
        assert marker.lower() in output.lower(), output
    finally:
        _finish(handle, sandbox_account)


# ── Job Object ───────────────────────────────────────────────


@pytest.mark.integration
def test_named_job_object(sandbox_account):
    handle = _start(sandbox_account)
    try:
        time.sleep(2)
        job = winapi.open_job_object(
            sandbox_job_name(sandbox_account),
            winapi.JOB_OBJECT_QUERY | winapi.JOB_OBJECT_TERMINATE,
        )
        winapi.close_handle(job)
    finally:
        _finish(handle, sandbox_account)


@pytest.mark.integration
def test_shell_inherits_job_object(sandbox_account):
    handle = _start(sandbox_account)
    try:
        _read_output(handle, timeout=5)
        _send_command(handle, "echo JOB_CHECK_MARKER")
        assert b"JOB_CHECK_MARKER" in _read_until(handle, b"JOB_CHECK_MARKER")

        job = winapi.open_job_object(
            sandbox_job_name(sandbox_account),
            winapi.JOB_OBJECT_QUERY | winapi.JOB_OBJECT_TERMINATE,
        )
        try:
            assert len(job_pids(job)) > 0
        finally:
            winapi.close_handle(job)
    finally:
        _finish(handle, sandbox_account)


@pytest.mark.integration
def test_child_inherits_job_object(sandbox_account):
    handle = _start(sandbox_account)
    try:
        _read_output(handle, timeout=5)
        _send_command(handle, "cmd /c echo CHILD_MARKER")
        assert b"CHILD_MARKER" in _read_until(handle, b"CHILD_MARKER")

        job = winapi.open_job_object(
            sandbox_job_name(sandbox_account),
            winapi.JOB_OBJECT_QUERY | winapi.JOB_OBJECT_TERMINATE,
        )
        try:
            assert len(job_pids(job)) >= 1
        finally:
            winapi.close_handle(job)
    finally:
        _finish(handle, sandbox_account)


@pytest.mark.integration
def test_stop_terminates_job(sandbox_account):
    handle = _start(sandbox_account)
    _read_output(handle, timeout=5)

    stop_sandbox(sandbox_account)
    winapi.wait_for_process(handle.runner_process)
    handle.close()

    with pytest.raises(OSError):
        winapi.open_job_object(
            sandbox_job_name(sandbox_account), winapi.JOB_OBJECT_QUERY,
        )


# ── Environment ──────────────────────────────────────────────


@pytest.mark.integration
def test_https_proxy_set(sandbox_account):
    handle = _start(
        sandbox_account,
        network_preset=NetworkPreset.claude_api_only,
        proxy_port=8080,
    )
    try:
        _read_output(handle, timeout=5)
        _send_command(handle, "echo %HTTPS_PROXY%")
        output = _read_until(handle, b"http://127.0.0.1:8080")
        assert b"http://127.0.0.1:8080" in output, output
    finally:
        _finish(handle, sandbox_account)


@pytest.mark.integration
def test_https_proxy_not_set(sandbox_account):
    handle = _start(sandbox_account, network_preset=NetworkPreset.none)
    try:
        _read_output(handle, timeout=5)
        _send_command(handle, "echo [%HTTPS_PROXY%]")
        output = _read_until(handle, b"[%HTTPS_PROXY%]")
        assert b"[%HTTPS_PROXY%]" in output, output
    finally:
        _finish(handle, sandbox_account)


# ── Account and token ────────────────────────────────────────


@pytest.mark.integration
def test_own_home_is_writable(sandbox_account):
    """The mounts live here, so a sandbox that could not write its own
    home would be useless.  Under the old restricted token this was
    denied even though the account owned the directory."""
    handle = _start(sandbox_account)
    try:
        _read_output(handle, timeout=10)
        _send_command(
            handle, r"echo probe > %USERPROFILE%\probe.txt && echo WROTE=OK"
        )
        output = _read_until(handle, b"WROTE=OK")
        assert b"WROTE=OK" in output, output
        assert b"denied" not in output.lower(), output
    finally:
        _finish(handle, sandbox_account)


@pytest.mark.integration
def test_the_shell_opens_in_the_sandbox_home(sandbox_account):
    """Otherwise a session starts in C:\\Windows\\System32, nowhere near
    the mounts."""
    handle = _start(sandbox_account)
    try:
        _read_output(handle, timeout=10)
        _send_command(handle, "echo HERE=%CD%")
        expected = str(identity.account_home(sandbox_account)).encode()
        output = _read_until(handle, expected)
        assert b"HERE=" + expected in output, output
    finally:
        _finish(handle, sandbox_account)


@pytest.mark.integration
def test_system_paths_still_reachable(sandbox_account):
    """Every sandbox account is in BUILTIN\\Users, which system paths
    already grant, so the shell can still run the tools it needs."""
    handle = _start(sandbox_account)
    try:
        _read_output(handle, timeout=10)
        _send_command(handle, r"type C:\Windows\System32\drivers\etc\hosts")
        output = _read_output(handle, timeout=5)
        assert b"denied" not in output.lower(), output
    finally:
        _finish(handle, sandbox_account)
