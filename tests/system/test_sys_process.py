"""Process isolation system tests (98-99)."""
from __future__ import annotations

import os
import re

from syshelp import configure, run_session


def test_98_host_env_not_inherited(pair, shell):
    """The shell gets its sandbox account's environment, not the host's: host env vars
    (secrets) don't leak, and TEMP / USERPROFILE are writable."""
    configure(pair.a.path, shell=shell.name)
    res = run_session(pair.a.path, shell, [
        shell.env_set("host-var", "SBXSYS_HOST_SECRET"),
        shell.write_in_env_dir("temp", "TEMP", "x"),
        shell.write_in_env_dir("home", "USERPROFILE", "x"),
    ], env={"SBXSYS_HOST_SECRET": "leaked"})
    res.expect("host-var", "DENIED")
    res.expect("temp", "OK")
    res.expect("home", "OK")


def test_99_runner_dacls_exclude_sandbox(pair):
    """The runner and its pseudo-console host hold the account's unstripped
    token and the shell runs as the same account, so their process and token
    DACLs name only SYSTEM and the host user, plus OWNER RIGHTS with no access
    (which takes away the owner's implicit rights). Read host-side."""
    import hostwin
    from probes import Shell
    from syshelp import LiveSession, job_names, sbx_status

    cmd = Shell("cmd")
    configure(pair.a.path, shell=cmd.name)
    s = LiveSession(pair.a.path, cmd)
    try:
        s.send([cmd.ready()])
        assert s.wait_probe("ready") == "OK"
        runner = sbx_status(pair.a.path)["pids"][0]
        allowed = {"SY", "OW", hostwin.account_sid(os.environ["USERNAME"])}
        # Unrestricted helpers: the runner and its pseudo-console host —
        # every child of the runner that isn't in the sandbox's job.
        in_job = set(hostwin.job_pids(job_names(pair.a.path)[0]))
        helpers = [runner] + [p for p, parent in hostwin.parent_pids().items()
                              if parent == runner and p not in in_job]
        assert len(helpers) >= 2, f"no pseudo-console host found under runner {runner}"
        checks = [(f"{what} of {pid}", read(pid)) for pid in helpers
                  for what, read in (("process", hostwin.process_dacl),
                                     ("token", hostwin.process_token_dacl))]
        for what, sddl in checks:
            aces = re.findall(r"\([^;]*;[^;]*;([^;]*);[^;]*;[^;]*;([^)]*)\)", sddl)
            trustees = {who for _, who in aces}
            assert trustees <= allowed, f"runner {what} DACL grants {trustees - allowed}: {sddl}"
            owner_rights = [rights for rights, who in aces if who == "OW"]
            assert owner_rights and all(r in ("", "0x0") for r in owner_rights),                 f"runner {what} DACL lacks a no-access OWNER RIGHTS entry: {sddl}"
    finally:
        s.close()
