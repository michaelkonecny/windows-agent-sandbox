"""System tests — the full stack, driven from outside.

A ConPtyShell stands in for the user's terminal: it launches the `sbx`
CLI inside a pseudoconsole, types at it, and asserts on what gets
rendered.  Nothing here reaches into the engine to do the work;
everything goes through the command line, so the CLI, the terminal relay
and the OS-level isolation are all exercised together.

Both the host and the sandbox run cmd, whose prompts are identical and
which repaint the screen as they go, so a bare "wait for a prompt" cannot
say which shell answered.  The sandbox's prompt is therefore renamed to
SBX> once it starts, leaving the ordinary drive-letter prompt to mean the
host.  Renaming the *host* prompt would not work: the sandbox shell
inherits the host process's environment, PROMPT included, so both shells
would end up looking the same again.

Scenarios come from specs/tests/system.md.  Groups whose prerequisites
fall outside this iteration are listed at the bottom of the file rather
than silently omitted.
"""

from __future__ import annotations

import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
import uuid
from pathlib import Path

import pytest

from conpty_harness import ConPtyShell
from jobs import sandbox_job_pids
from sbx import winapi
from sbx.identity import account_name
from sbx.process import stop_sandbox

pytestmark = pytest.mark.system

REPO_ROOT = Path(__file__).parent.parent

# git-bash is slow to reach its first prompt.
PROMPT_TIMEOUT = 25.0
STEP_TIMEOUT = 15.0

CMD_PROMPT = r"[A-Za-z]:\\[^\n]*>"  # an unrenamed cmd prompt: the host
SANDBOX_PROMPT = r"SBX>"
GIT_BASH = r"C:\Program Files\Git\bin\bash.exe"


def sbx(*args: str) -> str:
    """The CLI command line, run out of the repo so `-m sbx` resolves."""
    return f'"{sys.executable}" -m sbx ' + " ".join(args)


@pytest.fixture(scope="module")
def sandboxes_ready(sandbox_group_ready):
    """The sandbox group exists and can reach what a runner needs.

    Each sandbox's account is created by `sbx create` itself, so nothing
    else has to be prepared: the credentials the CLI reads are written by
    create, not by a fixture.
    """
    return sandbox_group_ready


def make_project(shell: str = "cmd", network: str = "none") -> Path:
    # Exactly twelve characters, which is the sandbox name limit, so the
    # directory name survives derivation intact and stays unique.
    project = Path(tempfile.gettempdir()) / f"sbx-{uuid.uuid4().hex[:8]}"
    (project / ".sandbox").mkdir(parents=True)
    (project / "work").mkdir()
    (project / "work" / "from_host.txt").write_text("HOSTFILE_CONTENT")
    (project / ".sandbox" / "config.json").write_text(
        json.dumps({
            "mounts": [{"source": ".", "target": "repo"}],
            "shell": shell,
            "network": network,
        }, indent=2),
        encoding="utf-8",
    )
    return project


def create_sandbox(project: Path) -> None:
    from sbx.engine import Engine

    Engine().create(str(project / ".sandbox" / "config.json"))


def teardown_sandbox(project: Path) -> None:
    from sbx.engine import Engine

    stop_quietly(project.name)
    try:
        Engine().destroy(str(project))
    except Exception:
        pass
    shutil.rmtree(project, ignore_errors=True)


def stop_quietly(name: str) -> None:
    try:
        stop_sandbox(name)
    except Exception:
        pass  # already stopped


@pytest.fixture
def sandbox(sandboxes_ready):
    """A created-but-not-started sandbox, torn down afterwards."""
    project = make_project()
    create_sandbox(project)
    try:
        yield project
    finally:
        teardown_sandbox(project)


def host_terminal(**kwargs) -> ConPtyShell:
    """A terminal sitting at the host prompt, `sbx start` not yet run."""
    term = ConPtyShell("cmd.exe", cwd=str(REPO_ROOT), **kwargs)
    term.start()
    term.expect(CMD_PROMPT, timeout=STEP_TIMEOUT)
    return term


def enter_sandbox(term: ConPtyShell, project: Path) -> None:
    """Run `sbx start` and wait until the sandbox shell is ready."""
    term.send_line(sbx("start", str(project)))
    term.expect(CMD_PROMPT, timeout=PROMPT_TIMEOUT)
    term.send_line("prompt SBX$G")
    term.expect(SANDBOX_PROMPT, timeout=STEP_TIMEOUT)


def sandbox_account(project: Path) -> str:
    """The local account a sandbox of this project runs as."""
    return account_name(project.name)


def sandbox_home(project: Path) -> str:
    return str(Path(r"C:\Users") / sandbox_account(project))


def sandbox_mount(project: Path) -> str:
    """Where the project appears inside its own sandbox.

    Directly in the account's home: the account is already per-sandbox,
    so there is no further subdirectory and the shell reaches it as
    ~/repo.
    """
    return str(Path(sandbox_home(project)) / "repo")


# ── Shell integration ────────────────────────────────────────


def test_shell_opens_and_runs_commands(sandbox):
    """The headline behaviour: `sbx start` drops the user into a working
    shell that is running as the sandbox user."""
    with host_terminal() as term:
        enter_sandbox(term, sandbox)
        # `whoami` cannot run once privileges are stripped, so the
        # username comes from the environment instead.
        term.send_line("echo USER=%username%")
        term.expect(rf"USER={sandbox_account(sandbox)}",
                    timeout=STEP_TIMEOUT)


def test_exit_returns_to_host_shell(sandbox):
    with host_terminal() as term:
        enter_sandbox(term, sandbox)
        term.send_line("exit")

        # Only the host still shows a drive-letter prompt, so this waits
        # for the host rather than for whichever shell repaints first.
        term.expect(CMD_PROMPT, timeout=PROMPT_TIMEOUT)
        term.send_line("echo AFTER=%username%")
        match = term.expect(r"AFTER=(\S+)", timeout=STEP_TIMEOUT)
        assert match.group(1).lower() != sandbox_account(sandbox)


def test_stop_from_outside_ends_the_session(sandbox):
    """`sbx stop` from another process returns the terminal to the host."""
    with host_terminal() as term:
        enter_sandbox(term, sandbox)
        term.send_line("echo READY=%username%")
        term.expect(rf"READY={sandbox_account(sandbox)}",
                    timeout=STEP_TIMEOUT)

        stop_sandbox(sandbox.name)

        term.expect(CMD_PROMPT, timeout=PROMPT_TIMEOUT)
        term.send_line("echo AFTER=%username%")
        match = term.expect(r"AFTER=(\S+)", timeout=STEP_TIMEOUT)
        assert match.group(1).lower() != sandbox_account(sandbox)


@pytest.mark.xfail(
    reason="ConPTY does not turn an 0x03 byte on its input pipe into a "
           "CTRL_C_EVENT for the attached client, so the running command "
           "is not interrupted. Reproduced with no sandbox involved: a "
           "bare ConPtyShell writing 0x03 leaves `ping -t` running, and "
           "neither borrowing the console to call GenerateConsoleCtrlEvent "
           "nor forcing ENABLE_PROCESSED_INPUT (already set) changes it. "
           "The spec's Ctrl+C edge case assumes otherwise; the eliminated "
           "mechanisms are listed in specs/notes-2.md.",
    strict=True,
)
def test_ctrl_c_interrupts_the_sandbox_command(sandbox):
    with host_terminal() as term:
        enter_sandbox(term, sandbox)
        term.send_line("ping -t 127.0.0.1")
        term.expect(r"Reply from|Pinging", timeout=STEP_TIMEOUT)

        term.write("\x03")

        # ping stops, cmd prints a fresh prompt, and the shell lives on.
        term.expect(SANDBOX_PROMPT, timeout=STEP_TIMEOUT)
        term.send_line("echo STILL=%RANDOM%")
        term.expect(r"STILL=\d+", timeout=STEP_TIMEOUT)


def test_colour_and_screen_clearing_render(sandbox):
    """Proves the sandbox shell has a real console rather than a pipe:
    `cls` erases the screen and `color` emits real SGR attributes."""
    pytest.importorskip("pyte")
    with host_terminal(capture_screen=True) as term:
        enter_sandbox(term, sandbox)
        term.send_line("cls")
        term.send_line("color 0A")
        term.send_line("echo GREEN=%RANDOM%")
        term.expect(r"GREEN=\d+", timeout=STEP_TIMEOUT)

        screen = term.screen()
        rendered = "\n".join(screen.display)
        assert "GREEN=" in rendered
        # cls cleared what came before it, including the command that
        # started the sandbox — the byte stream still holds it.
        assert "-m sbx start" not in rendered
        assert "-m sbx start" in term.read_all()

        foregrounds = {
            char.fg for line in screen.buffer.values()
            for char in line.values() if char.data.strip()
        }
        # ConPTY emits colour as a truecolor SGR, so pyte reports a hex
        # value rather than a palette name.
        assert foregrounds & {"green", "00ff00"}, sorted(foregrounds)


def test_resize_propagates_into_the_sandbox(sandbox):
    with host_terminal(cols=120, rows=40) as term:
        enter_sandbox(term, sandbox)

        term.resize(90, 28)
        term.send_line("mode con")
        term.expect(r"Lines:\s+28", timeout=STEP_TIMEOUT)
        term.expect(r"Columns:\s+90", timeout=STEP_TIMEOUT)


@pytest.mark.skipif(
    not os.path.isfile(GIT_BASH), reason="git-bash not installed"
)
def test_git_bash_under_conpty(sandboxes_ready):
    """git-bash is the default shell, and no longer a special case.

    Under the previous design a Cygwin shell could not start under a
    restricted token at all, and the carve-out that let it start cost it
    its isolation. It now runs under the same arrangement as every other
    shell, and gets the same isolation.
    """
    project = make_project(shell="git-bash")
    other = make_project()
    create_sandbox(project)
    create_sandbox(other)
    try:
        with host_terminal() as term:
            term.send_line(sbx("start", str(project)))
            term.expect(r"\$", timeout=PROMPT_TIMEOUT)
            term.send_line("echo SHELL_IS=$0")
            term.expect(r"SHELL_IS=\S*bash", timeout=STEP_TIMEOUT)

            term.send_line("ls --color=auto")
            term.send_line("echo LISTED=$?")
            term.expect(r"LISTED=\d", timeout=STEP_TIMEOUT)

            # The whole point of the iteration: git-bash stopped being a
            # special case, so it gets the isolation every other shell
            # gets. Under the old carve-out it could read this.
            term.send_line(f"ls /c/Users/{sandbox_account(other)}/repo")
            term.expect(r"(?i)permission denied|no such file",
                        timeout=STEP_TIMEOUT)
            assert "HOSTFILE_CONTENT" not in term.read_all()

            # Its own mount is reachable as ~/repo, which is what the
            # sandbox home being the account's own home buys.
            term.send_line("cat ~/repo/work/from_host.txt")
            term.expect(r"HOSTFILE_CONTENT", timeout=STEP_TIMEOUT)
    finally:
        teardown_sandbox(other)
        teardown_sandbox(project)


# ── Filesystem isolation ─────────────────────────────────────


def test_mount_is_readable_and_writable(sandbox):
    """The project appears at its mount target inside the sandbox, and
    writes there land back on the host path."""
    with host_terminal() as term:
        enter_sandbox(term, sandbox)
        mount = sandbox_mount(sandbox)

        term.send_line(rf"type {mount}\work\from_host.txt")
        term.expect(r"HOSTFILE_CONTENT", timeout=STEP_TIMEOUT)

        term.send_line(rf"echo SANDBOX_WROTE_IT> {mount}\work\out.txt")
        term.send_line("echo WROTE=%RANDOM%")
        term.expect(r"WROTE=\d+", timeout=STEP_TIMEOUT)

    written = sandbox / "work" / "out.txt"
    assert written.exists(), "the sandbox write never reached the host path"
    assert "SANDBOX_WROTE_IT" in written.read_text()


def test_one_sandbox_cannot_read_anothers_mount(sandbox):
    """The point of the per-sandbox account.

    Sandbox B's backing path is ACL'd for B's account alone, and A's token
    carries no identity that appears on it.
    """
    other = make_project()
    (other / "work" / "from_host.txt").write_text("OTHER_SECRET")
    create_sandbox(other)
    try:
        with host_terminal() as term:
            enter_sandbox(term, sandbox)

            # Its own mount is readable, so a denial below is about B
            # specifically rather than everything being unreachable.
            term.send_line(rf"type {sandbox_mount(sandbox)}\work\from_host.txt")
            term.expect(r"HOSTFILE_CONTENT", timeout=STEP_TIMEOUT)

            term.send_line(rf"type {sandbox_mount(other)}\work\from_host.txt")
            term.expect(r"(?i)denied|cannot find", timeout=STEP_TIMEOUT)
            assert "OTHER_SECRET" not in term.read_all()
    finally:
        teardown_sandbox(other)


def test_host_changes_show_up_in_the_mount(sandbox):
    """A bind link redirects rather than copies, so a file the host writes
    after the sandbox started is visible immediately."""
    with host_terminal() as term:
        enter_sandbox(term, sandbox)

        (sandbox / "work" / "late.txt").write_text("WRITTEN_AFTER_START")
        term.send_line(rf"type {sandbox_mount(sandbox)}\work\late.txt")
        term.expect(r"WRITTEN_AFTER_START", timeout=STEP_TIMEOUT)


def test_system_paths_are_readable(sandbox):
    """The restriction is not blanket: every sandbox account is in
    BUILTIN\\Users, which system paths already grant, so the tools
    the agent needs stay reachable."""
    with host_terminal() as term:
        enter_sandbox(term, sandbox)
        term.send_line(r"type C:\Windows\System32\drivers\etc\hosts")
        term.expect(r"(?i)localhost|# Copyright", timeout=STEP_TIMEOUT)


@pytest.mark.xfail(
    reason="System paths are reachable through BUILTIN\\Users, which "
           "every sandbox account belongs to, so a sandbox inherits "
           "whatever that group may do, and Users has write on "
           "C:\\Windows\\Temp by default. The spec calls system-path "
           "access read-only; it is not enforced, and any location "
           "Users can write is a channel between sandboxes. See "
           "specs/notes-2.md.",
    strict=True,
)
def test_system_paths_are_not_writable(sandbox):
    """The spec grants system paths read-only, so writing under
    C:\\Windows must fail even where the sandbox can read."""
    probe = Path(r"C:\Windows\Temp\sbx-probe.txt")
    probe.unlink(missing_ok=True)
    try:
        with host_terminal() as term:
            enter_sandbox(term, sandbox)
            term.send_line(rf"echo nope> {probe}")
            term.expect(r"(?i)denied", timeout=STEP_TIMEOUT)
        assert not probe.exists()
    finally:
        probe.unlink(missing_ok=True)


def test_paths_outside_any_mount_are_denied(sandbox):
    """A path in the host user's temp directory is outside every mount,
    and the sandbox's account appears nowhere on it.

    Its own home is a different matter and is writable — that is where the
    mounts live; see test_own_home_is_writable in tests/test_process.py.
    """
    outside = Path(tempfile.gettempdir()) / f"outside-{uuid.uuid4().hex[:8]}"
    outside.write_text("OUTSIDE_SECRET")
    try:
        with host_terminal() as term:
            enter_sandbox(term, sandbox)
            term.send_line(rf"type {outside}")
            term.expect(r"(?i)denied|cannot find", timeout=STEP_TIMEOUT)
            assert "OUTSIDE_SECRET" not in term.read_all()
    finally:
        outside.unlink(missing_ok=True)


# ── Privilege isolation ──────────────────────────────────────


def test_cannot_kill_a_host_process(sandbox):
    """A sandbox must not reach processes belonging to the host user.

    Kills a throwaway process rather than the test runner: if the
    isolation ever fails, the cost is a lost `ping` and a red test, not a
    dead test session.
    """
    victim = subprocess.Popen(
        ["ping", "-t", "127.0.0.1"],
        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
    )
    try:
        assert victim.poll() is None, "the throwaway process died early"
        with host_terminal() as term:
            enter_sandbox(term, sandbox)
            term.send_line(f"taskkill /F /PID {victim.pid}")
            # taskkill reports "Not enough memory
            # resources are available", which is Windows being misleading
            # about a denial rather than anything to do with memory — so
            # match any error and let the survival check below carry the
            # weight.
            term.expect(r"(?i)ERROR|denied", timeout=STEP_TIMEOUT)

        time.sleep(1)
        assert victim.poll() is None, "the sandbox killed a host process"
    finally:
        victim.kill()
        victim.wait(timeout=10)


def test_cannot_create_a_user(sandbox):
    probe = "sbx-probe-user"
    try:
        with host_terminal() as term:
            enter_sandbox(term, sandbox)
            term.send_line(f"net user {probe} Pa55w0rd!x /add")
            term.expect(r"(?i)denied|not have the required|error",
                        timeout=STEP_TIMEOUT)

        assert not winapi.user_exists(probe), "the sandbox created an account"
    finally:
        if winapi.user_exists(probe):
            winapi.delete_user(probe)


def test_registry_write_is_blocked(sandbox):
    """Machine-wide registry stays read-only: readable, not writable."""
    key = r"HKLM\SOFTWARE\sbx-probe-key"
    try:
        with host_terminal() as term:
            enter_sandbox(term, sandbox)

            term.send_line(r"reg query HKLM\SOFTWARE\Microsoft /ve")
            term.expect(r"(?i)HKEY_LOCAL_MACHINE|SOFTWARE", timeout=STEP_TIMEOUT)

            term.send_line(f"reg add {key} /f")
            term.expect(r"(?i)denied|error", timeout=STEP_TIMEOUT)

        assert not _registry_key_exists(r"SOFTWARE\sbx-probe-key")
    finally:
        _delete_registry_key(r"SOFTWARE\sbx-probe-key")


def _registry_key_exists(subkey: str) -> bool:
    import winreg

    try:
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, subkey):
            return True
    except OSError:
        return False


def _delete_registry_key(subkey: str) -> None:
    import winreg

    try:
        winreg.DeleteKey(winreg.HKEY_LOCAL_MACHINE, subkey)
    except OSError:
        pass


# ── Job Object containment ───────────────────────────────────


def test_deep_process_tree_is_tracked(sandbox):
    """Job membership is inherited all the way down, not just one level.

    A grandchild several `cmd /c` hops from the shell still belongs to the
    sandbox's job — which is what lets the proxy attribute its
    connections and lets stop take the whole tree.
    """
    with host_terminal() as term:
        enter_sandbox(term, sandbox)
        before = len(sandbox_job_pids(sandbox.name))

        term.send_line("start /b cmd /c cmd /c ping -t 127.0.0.1")
        term.send_line("echo SPAWNED=%RANDOM%")
        term.expect(r"SPAWNED=\d+", timeout=STEP_TIMEOUT)
        time.sleep(2)

        after = sandbox_job_pids(sandbox.name)
        assert len(after) > before, (
            f"expected the nested processes to join the job, "
            f"had {before} and now {len(after)}"
        )


def test_stop_terminates_the_process_tree(sandbox):
    """Children join the sandbox's Job Object, so stopping it takes the
    whole tree rather than just the shell."""
    job_name = f"Global\\sbx-job-{sandbox.name}"
    with host_terminal() as term:
        enter_sandbox(term, sandbox)
        term.send_line("start /b ping -t 127.0.0.1")
        term.send_line("echo SPAWNED=%RANDOM%")
        term.expect(r"SPAWNED=\d+", timeout=STEP_TIMEOUT)

        job = winapi.open_job_object(job_name, winapi.JOB_OBJECT_QUERY)
        winapi.close_handle(job)

        stop_sandbox(sandbox.name)
        term.expect(CMD_PROMPT, timeout=PROMPT_TIMEOUT)

    with pytest.raises(OSError):
        winapi.open_job_object(job_name)


# ── Lifecycle ────────────────────────────────────────────────


def test_start_after_stop(sandbox):
    """A stopped sandbox restarts cleanly — the named pipes and Job Object
    from the previous run must not linger."""
    for attempt in ("first", "second"):
        with host_terminal() as term:
            enter_sandbox(term, sandbox)
            term.send_line(f"echo RUN={attempt}")
            term.expect(rf"RUN={attempt}", timeout=STEP_TIMEOUT)
            term.send_line("exit")
            term.expect(CMD_PROMPT, timeout=PROMPT_TIMEOUT)
        stop_quietly(sandbox.name)


def test_double_start_is_refused(sandbox):
    """Starting a sandbox that is already running must say so, rather than
    quietly opening a second shell against the same named pipes."""
    with host_terminal() as first:
        enter_sandbox(first, sandbox)

        with host_terminal() as second:
            second.send_line(sbx("start", str(sandbox)))
            second.expect(r"(?i)error|already|in use|traceback",
                          timeout=PROMPT_TIMEOUT)


def test_two_sandboxes_run_at_once(sandbox):
    """Concurrent sandboxes must not collide: each gets its own named
    pipes, its own Job Object and its own account."""
    other = make_project()
    create_sandbox(other)
    try:
        with host_terminal() as first, host_terminal() as second:
            enter_sandbox(first, sandbox)
            enter_sandbox(second, other)

            first.send_line("echo FIRST=%username%")
            first.expect(rf"FIRST={sandbox_account(sandbox)}",
                         timeout=STEP_TIMEOUT)
            second.send_line("echo SECOND=%username%")
            second.expect(rf"SECOND={sandbox_account(other)}",
                          timeout=STEP_TIMEOUT)

            assert sandbox_job_pids(sandbox.name)
            assert sandbox_job_pids(other.name)
    finally:
        teardown_sandbox(other)


def test_full_round_trip():
    """create, start, stop, destroy — after which the Job Object is gone
    and the mount point no longer exists."""
    project = make_project()
    create_sandbox(project)
    mount_root = Path(sandbox_home(project))
    assert (mount_root / "repo").exists(), "create did not set up the mount"

    try:
        with host_terminal() as term:
            enter_sandbox(term, project)
            term.send_line("echo ROUNDTRIP=%username%")
            term.expect(rf"ROUNDTRIP={sandbox_account(project)}",
                        timeout=STEP_TIMEOUT)
            term.send_line("exit")
            term.expect(CMD_PROMPT, timeout=PROMPT_TIMEOUT)

        stop_quietly(project.name)

        from sbx.engine import Engine
        Engine().destroy(str(project))

        with pytest.raises(OSError):
            winapi.open_job_object(f"Global\\sbx-job-{project.name}")
        assert not (mount_root / "repo").exists()
    finally:
        teardown_sandbox(project)


# ── Network isolation ────────────────────────────────────────


def wfp_rules_installed() -> bool:
    result = subprocess.run(
        ["powershell", "-NoProfile", "-Command",
         "(Get-NetFirewallRule -DisplayName 'sbx-block-egress'"
         " -ErrorAction SilentlyContinue | Measure-Object).Count"],
        capture_output=True, text=True,
    )
    return result.stdout.strip() not in ("", "0")


def host_has_internet() -> bool:
    """Without this the egress test passes for the wrong reason: on an
    offline machine everything is blocked, rules or no rules."""
    import urllib.error
    import urllib.request

    try:
        with urllib.request.urlopen("https://example.com", timeout=10):
            return True
    except (urllib.error.URLError, OSError):
        return False


def test_preset_none_has_no_egress(sandbox):
    """Verifies Network mechanism → Per preset (none).

    The kernel-level backstop, and the only network layer that does not
    depend on the sandbox cooperating: nothing is told to use a proxy
    here, and the traffic still does not leave.
    """
    if not wfp_rules_installed():
        pytest.skip("WFP rules are not installed; run `sbx install` first")
    if not host_has_internet():
        pytest.skip("the host itself has no internet, so a block proves nothing")

    with host_terminal() as term:
        enter_sandbox(term, sandbox)
        term.send_line(
            'powershell -NoProfile -Command "try { Invoke-WebRequest '
            "-Uri 'https://example.com' -UseBasicParsing -TimeoutSec 15 "
            "| Out-Null; 'EGRESS=REACHED' } catch { 'EGRESS=BLOCKED' }\""
        )
        term.expect(r"EGRESS=BLOCKED", timeout=45.0)


# ── Account lifecycle ────────────────────────────────────────


def profile_dir(project: Path) -> Path:
    return Path(sandbox_home(project))


def diverted_profile_dir(project: Path) -> Path:
    """Where Windows puts the profile when a directory is already sitting
    at the unsuffixed path — the failure the create ordering avoids."""
    return Path(f"{sandbox_home(project)}.{os.environ['COMPUTERNAME']}")


def test_create_makes_a_hidden_account_with_a_profile(sandboxes_ready):
    """Verifies Sandbox lifecycle → Create."""
    project = make_project()
    create_sandbox(project)
    try:
        account = sandbox_account(project)

        assert account in winapi.list_users()
        members = [
            m.rsplit(chr(92), 1)[-1]
            for m in winapi.local_group_members("sbx-sandboxes")
        ]
        assert account in members, members
        # Hidden so a machine with several sandboxes does not grow a
        # sign-in screen full of them. It changes nothing about rights.
        assert winapi.account_is_hidden(account)

        # The unsuffixed path: the suffixed form would mean a directory
        # existed before the first logon, and the mounts would then be
        # somewhere ~ never points at.
        assert profile_dir(project).exists()
        assert not diverted_profile_dir(project).exists()
    finally:
        teardown_sandbox(project)


def test_destroy_takes_the_account_and_its_profile(sandboxes_ready):
    """Verifies Sandbox lifecycle → Destroy."""
    from sbx.engine import Engine

    project = make_project()
    create_sandbox(project)
    account = sandbox_account(project)
    assert winapi.user_exists(account)

    Engine().destroy(str(project))
    shutil.rmtree(project, ignore_errors=True)

    assert not winapi.user_exists(account)
    assert not profile_dir(project).exists()
    assert not winapi.account_is_hidden(account)


def test_a_leftover_account_is_reclaimed(sandboxes_ready):
    """Verifies Edge cases.

    The stale account is removed and recreated rather than reused, so it
    cannot carry old ACLs or group membership into the new sandbox.
    """
    from sbx.store import Store

    project = make_project()
    create_sandbox(project)
    try:
        account = sandbox_account(project)
        # Only the store record goes, as a destroy that died midway would
        # leave things.
        Store().remove(project.resolve())
        assert winapi.user_exists(account), "nothing was left to reclaim"

        create_sandbox(project)

        assert winapi.user_exists(account)
        assert profile_dir(project).exists()
        with host_terminal() as term:
            enter_sandbox(term, project)
            term.send_line(rf"type {sandbox_mount(project)}\work\from_host.txt")
            term.expect(r"HOSTFILE_CONTENT", timeout=STEP_TIMEOUT)
    finally:
        teardown_sandbox(project)


# ── Naming ───────────────────────────────────────────────────


def named_project(directory: str) -> Path:
    """A project whose directory name is what the sandbox name derives
    from, rather than the usual already-legal uuid."""
    project = Path(tempfile.gettempdir()) / directory
    shutil.rmtree(project, ignore_errors=True)
    (project / ".sandbox").mkdir(parents=True)
    (project / "work").mkdir()
    (project / "work" / "from_host.txt").write_text("HOSTFILE_CONTENT")
    (project / ".sandbox" / "config.json").write_text(
        json.dumps({
            "mounts": [{"source": ".", "target": "repo"}],
            "shell": "cmd",
            "network": "none",
        }, indent=2),
        encoding="utf-8",
    )
    return project


def destroy_quietly(project: Path) -> None:
    from sbx.engine import Engine

    try:
        Engine().destroy(str(project))
    except Exception:
        pass
    shutil.rmtree(project, ignore_errors=True)


def test_the_name_defaults_to_the_project_directory(sandboxes_ready):
    """Verifies Sandbox name.

    Truncated to 12, not cut at a segment boundary: `windows-agen` is ugly
    but distinctive, where stopping at a boundary would give the generic
    and misleading `windows`.
    """
    project = named_project("windows-agent-sandbox")
    try:
        result = subprocess.run(
            [sys.executable, "-m", "sbx", "create",
             str(project / ".sandbox" / "config.json")],
            cwd=str(REPO_ROOT), capture_output=True, text=True,
        )
        assert result.returncode == 0, result.stderr
        assert "windows-agen" in result.stdout, result.stdout
        assert winapi.user_exists("sbx-windows-agen")
    finally:
        destroy_quietly(project)


def test_a_name_collision_offers_an_editable_suggestion(sandboxes_ready):
    """Verifies Sandbox name.

    The suggestion arrives already typed at the cursor, so Enter accepts
    it and editing it first is just typing.
    """
    base = f"c{uuid.uuid4().hex[:4]}"
    first = named_project(base)
    second = named_project(f"{base}-other")
    try:
        create_sandbox(first)

        with host_terminal() as term:
            term.send_line(sbx(
                "create", str(second / ".sandbox" / "config.json"),
                "--name", base,
            ))
            term.expect(r"choose another name:", timeout=PROMPT_TIMEOUT)
            # The conflicting project, and the suggestion already typed.
            assert str(first) in term.read_all()
            term.expect(rf"{base}2", timeout=STEP_TIMEOUT)

            term.write("\r")
            term.expect(rf"sandbox created: {base}2", timeout=PROMPT_TIMEOUT)

        assert winapi.user_exists(f"sbx-{base}2")
    finally:
        destroy_quietly(second)
        destroy_quietly(first)


def test_an_edited_suggestion_is_used_instead(sandboxes_ready):
    base = f"c{uuid.uuid4().hex[:4]}"
    chosen = f"e{uuid.uuid4().hex[:4]}"
    first = named_project(base)
    second = named_project(f"{base}-other")
    try:
        create_sandbox(first)

        with host_terminal() as term:
            term.send_line(sbx(
                "create", str(second / ".sandbox" / "config.json"),
                "--name", base,
            ))
            term.expect(r"choose another name:", timeout=PROMPT_TIMEOUT)
            term.expect(rf"{base}2", timeout=STEP_TIMEOUT)

            # Backspace over the suggestion, exactly as a user would: it
            # is the console's own line editing handling this.
            term.write("\b" * len(f"{base}2"))
            term.send_line(chosen)
            term.expect(rf"sandbox created: {chosen}", timeout=PROMPT_TIMEOUT)

        assert winapi.user_exists(f"sbx-{chosen}")
        assert not winapi.user_exists(f"sbx-{base}2")
    finally:
        destroy_quietly(second)
        destroy_quietly(first)


def test_without_a_console_a_collision_is_not_resolved_silently(
    sandboxes_ready,
):
    """A name the user did not choose must never become an account."""
    base = f"c{uuid.uuid4().hex[:4]}"
    first = named_project(base)
    second = named_project(f"{base}-other")
    try:
        create_sandbox(first)

        result = subprocess.run(
            [sys.executable, "-m", "sbx", "create",
             str(second / ".sandbox" / "config.json"), "--name", base],
            cwd=str(REPO_ROOT), capture_output=True, text=True,
            creationflags=subprocess.DETACHED_PROCESS,
        )

        assert result.returncode != 0
        assert "already used by" in result.stdout + result.stderr
        assert not winapi.user_exists(f"sbx-{base}2")
    finally:
        destroy_quietly(second)
        destroy_quietly(first)


# ── Not covered here ─────────────────────────────────────────
#
# The remaining network scenarios (claude-api-only, all, DNS blocking,
# proxy-crash fallback) need a proxy that enforces on the SNI, which it
# does not yet. Preset none is covered above: it needs only the WFP
# backstop, which install now puts in place.
#
# The remaining privilege scenarios (taskkill against a host PID,
# `net user /add`, registry writes) and deep process-tree tracking are
# deferred too: test_paths_outside_any_mount_are_denied and
# test_stop_terminates_the_process_tree already cover those mechanisms,
# one level less deep.
