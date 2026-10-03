"""Lifecycle system tests (74-80). Ordered by number; 80 runs last."""
from __future__ import annotations

import hashlib
import re
from pathlib import Path

import hostwin
from probes import Shell
from syshelp import (
    SBX_HOME, LiveSession, account, configure, host_curl, job_names, profile, sbx, sbx_list,
    sbx_status, wait_output, wait_until, workspace,
)

DEFAULT_SHELL = Shell("git-bash")  # what `sbx init` scaffolds
GROUP = "sbx-users"


def _snapshot(root: Path) -> dict[str, str]:
    return {
        str(p.relative_to(root)): hashlib.sha256(p.read_bytes()).hexdigest()
        for p in sorted(root.rglob("*")) if p.is_file()
    }


def _sbx_rules(sid: str) -> list[str]:
    return sorted(hostwin.firewall_rules_for_sid(sid))


def test_74_install(world):
    res = sbx("install", timeout=300)
    assert res.returncode == 0, res.stderr
    world.installed = True

    sid = hostwin.account_sid(GROUP)
    assert sid, f"{GROUP} group missing after install"
    rules = _sbx_rules(sid)
    assert rules, f"no firewall rules scoped to {GROUP} ({sid})"
    assert hostwin.sbx_accounts() == [], "install created a sandbox account"
    world.notes["group_sid"] = sid
    world.notes["rules"] = rules


def test_75_install_again(installed):
    res = sbx("install", timeout=300)
    assert res.returncode == 0, res.stderr
    sid = hostwin.account_sid(GROUP)
    assert sid == installed.notes.get("group_sid"), f"{GROUP} was recreated"
    assert _sbx_rules(sid) == installed.notes["rules"], "firewall rules changed or duplicated"


def test_76_init_register(installed):
    a = installed.a
    installed.notes["a_before"] = None
    res = sbx("init", str(a.path))
    assert res.returncode == 0, res.stderr
    installed.notes["a_before"] = _snapshot(a.path)

    res = sbx("register", str(a.path))
    assert res.returncode == 0, res.stderr

    user = hostwin.local_user(account(a.name))
    assert user, f"no account {account(a.name)}"
    assert user["PasswordExpires"] == "", "password expires"
    assert not user["UserMayChangePassword"]
    assert account(a.name).lower() in [m.lower() for m in hostwin.group_members(GROUP)]
    assert hostwin.hidden_from_sign_in(account(a.name))
    assert profile(a.name).is_dir(), "no profile created at register"

    listing = {p.name for p in (workspace(a.name) / "repo").iterdir()}
    assert {"secret.txt", ".sandbox"} <= listing
    assert sbx_list().get(a.name) == "registered"


def test_77_start_unprivileged(installed):
    """The runner is checked host-side; the shell from inside, with whoami —
    the host may only query a shell (and synchronize), not open its token."""
    a = installed.a
    cmd = Shell("cmd")
    configure(a.path, shell=cmd.name)
    s = LiveSession(a.path, cmd)
    try:
        s.send([cmd.ready()])
        assert s.wait_probe("ready") == "OK"

        pids = sbx_status(a.path).get("pids")
        assert pids, "sbx status lists no PIDs for a running sandbox"
        runner = pids[0]
        assert hostwin.process_owner(runner).lower() == account(a.name)
        in_job = hostwin.job_pids(job_names(a.path)[0])
        assert set(in_job) <= set(pids), f"status PIDs {pids} miss job PIDs {in_job}"
        parents = hostwin.parent_pids()
        shells = [p for p in pids if parents.get(p) == runner]
        assert len(shells) == 1, f"expected one shell under runner {runner}, got {shells}"
        shell = shells[0]
        assert shell in in_job, "shell is not in the sandbox Job Object"
        s.send(["whoami /user", "whoami /groups | find \"Mandatory Label\""])
        wait_output(s, rf"\\{re.escape(account(a.name))}\s+S-1-5-21-", timeout=20)
        label = wait_output(s, r"Mandatory Label\\(\w+) Mandatory Level", timeout=20).group(1)
        assert label == "Medium", f"shell runs at {label} integrity"
    except BaseException:
        s.kill()
        raise
    finally:
        # Back to init's bytes: test 79 compares the project to its snapshot.
        configure(a.path, shell=DEFAULT_SHELL.name)
    assert s.close() == 0


def test_78_stop_kills_tree(installed):
    a = installed.a
    s = LiveSession(a.path, DEFAULT_SHELL)
    try:
        s.send([DEFAULT_SHELL.background_child(), DEFAULT_SHELL.ready()])
        assert s.wait_probe("ready") == "OK"
        job = job_names(a.path)[0]
        assert wait_until(lambda: len(hostwin.job_pids(job)) >= 2, 5), \
            "background child never joined the Job Object"
        pids = set(sbx_status(a.path)["pids"]) | set(hostwin.job_pids(job))

        res = sbx("stop", str(a.path))
        assert res.returncode == 0, res.stderr
        alive = lambda: [p for p in pids if hostwin.process_alive(p)]
        assert wait_until(lambda: not alive(), 5), f"still alive after stop: {alive()}"
        assert sbx_list().get(a.name) == "stopped"
    finally:
        s.kill()


def test_79_unregister(installed):
    a = installed.a
    name, sid = account(a.name), hostwin.account_sid(account(a.name))
    home = profile(a.name)
    # icacls prints a live account by name, a deleted one's ACE by SID.
    granted = lambda: hostwin.acl_mentions(str(a.path), name) or hostwin.acl_mentions(str(a.path), sid)
    assert granted(), "sandbox account never granted on project dir"

    res = sbx("unregister", str(a.path))
    assert res.returncode == 0, res.stderr

    assert not (home / a.name / "repo").exists(), "bind link survived unregister"
    assert not granted(), "sandbox account ACE survived unregister"
    assert hostwin.local_user(account(a.name)) is None, "account survived unregister"
    assert sid not in hostwin.profile_paths(), "profile survived unregister"
    assert not home.exists(), "profile directory survived unregister"
    assert a.name not in sbx_list()
    assert _snapshot(a.path) == installed.notes["a_before"], "project files changed"


def test_80_uninstall(installed):
    group_sid = hostwin.account_sid(GROUP)
    accounts = hostwin.sbx_accounts()
    proxy_pid = None
    pid_file = SBX_HOME / "proxy.pid"
    if pid_file.exists():
        import json
        proxy_pid = json.loads(pid_file.read_text()).get("pid")

    res = sbx("uninstall", timeout=300)
    assert res.returncode == 0, res.stderr

    assert hostwin.sbx_accounts() == [], f"sandbox accounts left: {hostwin.sbx_accounts()}"
    for name in accounts:
        assert not hostwin.hidden_from_sign_in(name), f"sign-in entry for {name} left"
    assert hostwin.account_sid(GROUP) is None, f"{GROUP} still exists"
    assert not _sbx_rules(group_sid), f"firewall rules scoped to {GROUP} remain"
    assert not (SBX_HOME / "credentials.json").exists()
    if proxy_pid:
        assert wait_until(lambda: not hostwin.process_alive(proxy_pid), 5), "proxy still running"
    assert not pid_file.exists(), "proxy PID file remains"
    users = Path(r"C:\Users")
    leftovers = [p for p in users.glob("sbx-*") if (p / "sbxsys-a").exists()]
    assert not leftovers, f"sandbox profiles with workspaces left: {leftovers}"

    # Test 95, second half: host egress works after uninstall.
    assert host_curl("https://example.com") == 0
