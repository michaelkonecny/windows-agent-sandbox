"""Per-sandbox accounts (136-141): Windows-native TLS, cross-sandbox process
isolation, the runner's OWNER RIGHTS lock, leftover and foreign accounts."""
from __future__ import annotations

import json
import re
import secrets
import sys

import hostwin
from probes import Shell
from syshelp import (
    SBX_HOME, PipedLiveSession, account, configure, job_names, run_elevated_cmd,
    run_session, sbx, sbx_list, sbx_status, wait_output, wait_until, write_config,
)

CMD = Shell("cmd")
BASH = Shell("git-bash")
CURL = r"C:\Windows\System32\curl.exe"


def _marker(stdout: str, name: str) -> str:
    """The value printed as `<name>=<value>` (first one after the command echo)."""
    found = re.findall(rf"{name}=(\S+)", stdout)
    real = [v for v in found if not v.startswith("%") and "{" not in v and "'" not in v]
    return real[-1] if real else ""


def test_136_system32_curl_strict_revocation(pair):
    """claude-api-only: System32 curl, default (strict) revocation, no proxy
    flag: api.anthropic.com completes TLS; example.com is refused."""
    b = pair.b
    configure(b.path, shell=CMD.name)
    res = run_session(b.path, CMD, [
        f'{CURL} -sS -o NUL -w "T136A=%{{http_code}}\\n" https://api.anthropic.com',
        f'{CURL} -sS -o NUL -w "T136B=%{{http_code}}\\n" https://example.com',
    ])
    assert _marker(res.stdout, "T136A") not in ("", "000"), res.stdout[-2000:]
    assert _marker(res.stdout, "T136B") == "000", res.stdout[-2000:]


def _iwr(tag: str, url: str) -> str:
    return (f'powershell -NoProfile -Command "try {{ \'{tag}=\' + (Invoke-WebRequest {url} '
            f'-UseBasicParsing).StatusCode }} catch {{ \'{tag}=\' + '
            f'[int]$_.Exception.Response.StatusCode + \' \' + $_.Exception.Message }}"')


def test_137_invoke_webrequest_without_proxy_flag(pair):
    """Windows PowerShell follows the account's Windows proxy: allowed host
    answers, others are refused; with preset none nothing gets out."""
    a, b = pair.a, pair.b
    configure(b.path, shell=CMD.name)
    res = run_session(b.path, CMD, [_iwr("T137A", "https://api.anthropic.com"),
                                    _iwr("T137B", "https://example.com")])
    assert re.search(r"T137A=(4\d\d|2\d\d)", res.stdout), res.stdout[-2000:]
    assert re.search(r"T137B=\S*.*403|T137B=0 .*(403|Forbidden)", res.stdout), res.stdout[-2000:]

    configure(a.path, shell=CMD.name)
    res = run_session(a.path, CMD, [_iwr("T137C", "https://api.anthropic.com")])
    assert not re.search(r"T137C=(4\d\d|2\d\d)", res.stdout), res.stdout[-2000:]


def test_138_git_default_schannel(pair):
    """Git's default backend (Schannel) works without RestrictedSids."""
    b = pair.b
    configure(b.path, shell=CMD.name, network="all")
    try:
        res = run_session(b.path, CMD, [
            "git ls-remote https://github.com/git/git HEAD",
            "echo T138=%errorlevel%",
        ])
    finally:
        configure(b.path, network="claude-api-only")
    # The pseudo-console may move the cursor between hash and HEAD, and the
    # echoed window title can run straight into the hash (no word boundary).
    assert re.search(r"[0-9a-f]{40}(?:\s|\x1b\[[0-9;]*[A-Za-z])+HEAD", res.stdout), \
        res.stdout[-2000:]
    assert "T138=0" in res.stdout


def test_139_cross_sandbox_processes(pair):
    """A can't end B's processes, nor signal B's git-bash."""
    a, b = pair.a, pair.b
    configure(b.path, shell=CMD.name)
    s = PipedLiveSession(b.path, CMD)
    try:
        s.send(["ping -n 120 127.0.0.1 > NUL"])
        assert wait_until(lambda: job_names(b.path), 30), "B's session never registered"
        job = job_names(b.path)[0]
        assert wait_until(lambda: len(hostwin.job_pids(job)) >= 2, 15), "ping never started"
        victims = [p for p in hostwin.job_pids(job)]
        assert victims, "no processes in B's job"
        configure(a.path, shell=CMD.name)
        res = run_session(a.path, CMD, [f"taskkill /f /pid {p}" for p in victims])
        assert "SUCCESS" not in res.stdout, res.stdout[-2000:]
        assert all(hostwin.process_alive(p) for p in victims), "A ended one of B's processes"
    finally:
        s.kill()

    if not BASH.installed():
        return
    configure(b.path, shell=BASH.name)
    s = PipedLiveSession(b.path, BASH)
    try:
        s.send(["echo CYGPID=$$", "sleep 120"])
        cygpid = wait_output(s, r"CYGPID=(\d+)").group(1)
        configure(a.path, shell=BASH.name)
        res = run_session(a.path, BASH, [f"kill -TERM {cygpid} 2>&1; echo T139=$?"])
        assert _marker(res.stdout, "T139") not in ("", "0"), res.stdout[-2000:]
        assert s.proc.poll() is None, "B's session ended — A signalled its bash"
        assert hostwin.job_pids(job_names(b.path)[0]), "B's job emptied"
    finally:
        s.kill()


def test_140_shell_cannot_open_its_runner(pair):
    """OWNER RIGHTS takes away the owner's implicit rights: the shell (same
    account) can't open its runner to read memory or rewrite its DACL."""
    a = pair.a
    configure(a.path, shell=CMD.name)
    s = PipedLiveSession(a.path, CMD)
    try:
        s.send(["echo up"])
        wait_output(s, r"\bup\b")
        runner = sbx_status(a.path)["pids"][0]
        probe = ("import ctypes; k=ctypes.windll.kernel32; "
                 f"h=k.OpenProcess(0x60010, 0, {runner}); "
                 "print('T140=' + ('OPEN' if h else 'DENIED'))")
        s.send([f'"{sys.executable}" -c "{probe}"'])
        result = wait_output(s, r"T140=(OPEN|DENIED)").group(1)
        assert result == "DENIED"
    finally:
        s.kill()


def _drop_record(name: str) -> None:
    """Forget a sandbox in the store only — its account stays behind, as after
    a crashed unregister."""
    store = SBX_HOME / "sandboxes.json"
    data = json.loads(store.read_text(encoding="utf-8"))
    store.write_text(json.dumps({k: v for k, v in data.items() if v["name"] != name}),
                     encoding="utf-8")


def test_141_leftover_and_foreign_accounts(installed):
    c = installed.project("sbxsys-c")
    write_config(c.path, [{"source": ".", "target": "repo"}], CMD.name, "none")
    sbx("register", str(c.path), check=True)
    old_sid = hostwin.account_sid(account(c.name))
    _drop_record(c.name)
    try:
        res = sbx("register", str(c.path))
        assert res.returncode == 0, res.stderr
        assert hostwin.account_sid(account(c.name)) not in (None, old_sid), "leftover not replaced"
    finally:
        sbx("unregister", str(c.path))

    d = installed.project("sbxsys-d")
    write_config(d.path, [{"source": ".", "target": "repo"}], CMD.name, "none")
    # At most 14 characters: a longer password makes `net user` ask Y/N and wait.
    run_elevated_cmd("net", "user", account(d.name), f"Fx-{secrets.token_hex(4)}!", "/add")
    try:
        assert hostwin.local_user(account(d.name)), "could not create the foreign account"
        res = sbx("register", str(d.path))
        assert res.returncode == 1
        assert account(d.name) in res.stderr and "Traceback" not in res.stderr
        assert hostwin.local_user(account(d.name)), "register removed someone else's account"
        assert d.name not in sbx_list()
    finally:
        run_elevated_cmd("net", "user", account(d.name), "/delete")
