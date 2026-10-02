"""TUI system test (130): the installed TUI driven by keystrokes in a real
cmd window (cmd hosted in an 80x24 ConPTY), with real UAC prompts
(auto-approved on the test VM). Runs just before test 80 (uninstall):
it uninstalls and reinstalls, which drops every earlier test's sandbox."""
from __future__ import annotations

import time

from console import CTRL_C, ENTER, ConsoleSession
from probes import Shell
from syshelp import REPO, SBX_TYPED, PipedLiveSession, sbx_list, wait_until

DOWN = "\x1b[B"
RIGHT = "\x1b[C"
CTRL_A = "\x01"   # Input: to start
CTRL_K = "\x0b"   # Input: delete to end
ADMIN = 300       # seconds an elevated step may take
# Typed straight after Ctrl+K in one burst, the next character can be lost
# (seen on the first edit of the folder field); a person never types that fast.
KEY_GAP_S = 0.5


def test_130_tui_journey(installed):
    project = installed.project("sbxsys-tui")
    c = ConsoleSession(str(REPO), cols=80, rows=24)
    try:
        c.expect("HOST>")
        c.line(SBX_TYPED)
        c.expect("Existing sandboxes", 60)

        # Uninstall from tool-wide settings → Welcome.
        c.type(",")
        c.expect(r"Uninstall \(asks for admin\)")
        c.type(ENTER)
        c.expect(r"Uninstall sbx\?")
        c.type(RIGHT + ENTER)
        c.expect(r"Install \(asks for admin\)", ADMIN)
        assert sbx_list() == {}

        # Install → (missing-shell warnings) → main.
        c.type(ENTER)
        seen = c.expect(r"shell not found|Existing sandboxes", ADMIN).group(0)
        if seen == "shell not found":
            c.type(ENTER)
            c.expect("Existing sandboxes", 30)

        # New sandbox: folder → Initialize → name → register.
        c.type(ENTER)                      # the only row: + New sandbox
        c.expect("Project folder")
        c.type(CTRL_A + CTRL_K)
        time.sleep(KEY_GAP_S)
        c.type(str(project.path) + ENTER)
        c.expect("Initialize a new config")
        c.type(ENTER)
        c.expect("New sandbox — Name")
        c.type(ENTER)
        c.expect("Existing sandboxes", ADMIN)   # back on main after register
        assert wait_until(lambda: project.name in sbx_list(), 30)
        assert project.config.is_file()

        # Start: the shell takes the terminal; exit hands it back.
        shell = Shell("git-bash")          # what Initialize scaffolds
        c.type(ENTER)
        # Typed ahead, while the TUI runs its start checks: reaches the
        # shell once it runs, and `s`/`x` in it trigger no TUI action.
        c.line("echo typeahead-sx-$((6*7))")
        c.expect("typeahead-sx-42", 120)
        c.line(shell.set_prompt())
        c.expect("SBX>", 30)
        c.line("exit 7")
        c.expect(r"Session ended \(exit 7\)", 60)

        # Stop a session started from the CLI; the list shows it running first.
        live = PipedLiveSession(project.path, shell)
        try:
            c.expect("running", 30)
            c.type("x")
            c.expect("Stopped " + project.name, 30)
            assert wait_until(lambda: sbx_list().get(project.name) == "stopped", 30)
        finally:
            live.kill()

        # Unregister: Del → confirm.
        c.type("\x1b[3~")
        c.expect(rf"Unregister {project.name}\?")
        c.type(RIGHT + ENTER)
        c.expect("Unregistered " + project.name, ADMIN)
        assert project.name not in sbx_list()

        c.type(CTRL_C)
        c.expect("HOST>", 30)
        assert "Traceback" not in c.text(), c.text()[-3000:]
    finally:
        c.close()
