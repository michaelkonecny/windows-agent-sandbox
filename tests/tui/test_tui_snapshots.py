"""Layout: one SVG baseline per screen and dialog state, at 80x24.

Paths show on screen, so fixtures live under a fixed folder (not tmp_path)
for the baselines to match on any machine. Update baselines with
`pytest tests/tui --snapshot-update` and review the SVGs."""
from __future__ import annotations

import os
import shutil
import threading
from pathlib import Path

import pytest

from conftest import SIZE, make_app, write_config
from fake_engine import FakeEngine, record
from sbx.errors import SandboxError
from sbx.tui.app import WAITING
from sbx.tui.confirm import ConfirmDialog
from sbx.tui.dialogs import LogView, MessageDialog, WaitOverlay
from sbx.tui.main_screen import ATTACH_NOTICE, MOUNTS_DIFFER

ROOT = Path(os.environ.get("SystemDrive", "C:") + "\\") / "sbx-tui-snapshots"


@pytest.fixture
def root():
    shutil.rmtree(ROOT, ignore_errors=True)
    ROOT.mkdir()
    yield ROOT
    shutil.rmtree(ROOT, ignore_errors=True)


@pytest.fixture
def project(root) -> Path:
    p = root / "code" / "my-project"
    p.mkdir(parents=True)
    return p


def with_config(project: Path) -> Path:
    return write_config(project, {
        "mounts": [{"source": ".", "target": "repo"},
                   {"source": "~/.config/some-tool.json", "target": "config/some-tool.json"}],
        "shell": "git-bash",
        "network": "claude-api-only",
    })


def two_sandboxes(project: Path) -> FakeEngine:
    return FakeEngine(records=[
        record("my-project", project, "running", 2),
        record("other-project", project.parent / "other-project"),
    ])


async def settle(pilot) -> None:
    await pilot.app.workers.wait_for_complete()
    await pilot.pause()


# A pressed Button shows an "active" style for 0.2 s.
BUTTON_EFFECT_S = 0.3


async def until_dialog(pilot, screen_type=MessageDialog) -> None:
    """A worker waiting on a dialog never completes: wait for the dialog."""
    for _ in range(100):
        if isinstance(pilot.app.screen, screen_type):
            await pilot.pause(BUTTON_EFFECT_S)  # the pressed button underneath settles
            return
        await pilot.pause(0.02)
    raise AssertionError(f"{screen_type.__name__} never showed")


def snap(snap_compare, app, run_before=None, press=()) -> bool:
    return snap_compare(app, press=press, terminal_size=SIZE, run_before=run_before)


# ── Welcome, main, tool settings ──────────────────────────────


def test_welcome(snap_compare, project):
    assert snap(snap_compare, make_app(FakeEngine(installed=False), project))


def test_main(snap_compare, project):
    assert snap(snap_compare, make_app(two_sandboxes(project), project))


def test_main_empty(snap_compare, project):
    assert snap(snap_compare, make_app(FakeEngine(), project))


def test_main_status_line(snap_compare, project, attach):
    attach.code = 1
    app = make_app(two_sandboxes(project), project, attach)

    async def run_before(pilot):
        await pilot.press("down", "enter")
        await settle(pilot)

    assert snap(snap_compare, app, run_before)


def test_tool_settings(snap_compare, project):
    assert snap(snap_compare, make_app(two_sandboxes(project), project), press=["comma"])


# ── Dialogs ───────────────────────────────────────────────────


def test_confirm_unregister_stopped(snap_compare, project):
    assert snap(snap_compare, make_app(two_sandboxes(project), project),
                press=["down", "delete"])


def test_confirm_unregister_running(snap_compare, project):
    assert snap(snap_compare, make_app(two_sandboxes(project), project), press=["delete"])


def test_confirm_uninstall(snap_compare, project):
    app = make_app(two_sandboxes(project), project)

    async def run_before(pilot):
        await pilot.press("comma", "enter")
        await until_dialog(pilot, ConfirmDialog)

    assert snap(snap_compare, app, run_before)


def test_confirm_unsaved(snap_compare, project):
    with_config(project)
    assert snap(snap_compare, make_app(two_sandboxes(project), project),
                press=["s", "right", "escape"])


def test_install_warnings(snap_compare, project):
    engine = FakeEngine(installed=False)
    engine.install_warnings = ["shell not found: pwsh (pwsh.exe)",
                               r"shell not found: git-bash (C:\Program Files\Git\bin\bash.exe)"]
    app = make_app(engine, project)

    async def run_before(pilot):
        await pilot.press("enter")
        await until_dialog(pilot)

    assert snap(snap_compare, app, run_before)


def test_start_refusal(snap_compare, project):
    engine = two_sandboxes(project)
    engine.fail["prepare_start"] = SandboxError(
        r"mount 'data': source does not exist: C:\code\data")
    app = make_app(engine, project)

    async def run_before(pilot):
        await pilot.press("down", "enter")
        await until_dialog(pilot)

    assert snap(snap_compare, app, run_before)


def runner_failed_app(project, attach):
    from sbx.process import RUNNER_FAILED
    attach.code = RUNNER_FAILED
    app = make_app(two_sandboxes(project), project, attach)
    app.runner_log = project.parent / "sbx-runner.log"
    app.runner_log.write_text(
        "\n".join(f"runner: step {i}" for i in range(250)) + "\nrunner: shell failed to start",
        encoding="utf-8",
    )
    return app


def test_runner_failure(snap_compare, project, attach):
    app = runner_failed_app(project, attach)

    async def run_before(pilot):
        await pilot.press("down", "enter")
        await until_dialog(pilot)

    assert snap(snap_compare, app, run_before)


def test_log_view(snap_compare, project, attach):
    app = runner_failed_app(project, attach)

    async def run_before(pilot):
        await pilot.press("down", "enter")
        await until_dialog(pilot)
        await pilot.press("right", "enter")
        await until_dialog(pilot, LogView)

    assert snap(snap_compare, app, run_before)


def test_waiting_overlay(snap_compare, project):
    app = make_app(two_sandboxes(project), project)

    async def run_before(pilot):
        await pilot.app.push_screen(WaitOverlay(WAITING))

    assert snap(snap_compare, app, run_before)


def test_starting_overlay(snap_compare, project):
    engine = two_sandboxes(project)
    engine.hold.clear()
    app = make_app(engine, project)

    async def run_before(pilot):
        await pilot.press("down", "enter")
        await until_dialog(pilot, WaitOverlay)
        # Release the parked start shortly after the screenshot is taken.
        threading.Timer(1.0, engine.hold.set).start()

    assert snap(snap_compare, app, run_before)


def test_attach_notice(snap_compare, project):
    app = make_app(two_sandboxes(project), project)

    async def run_before(pilot):
        await pilot.app.push_screen(WaitOverlay(f"{ATTACH_NOTICE}\n{MOUNTS_DIFFER}"))

    assert snap(snap_compare, app, run_before)


# ── New sandbox wizard ────────────────────────────────────────


def wizard_app(project, engine=None):
    engine = engine or two_sandboxes(project.parent / "elsewhere")
    return make_app(engine, project)


OPEN_WIZARD = ["down", "down", "enter"]


def test_wizard_folder(snap_compare, project):
    assert snap(snap_compare, wizard_app(project), press=OPEN_WIZARD)


def test_wizard_folder_has_sandbox(snap_compare, project):
    assert snap(snap_compare, wizard_app(project, two_sandboxes(project)), press=OPEN_WIZARD)


def test_wizard_folder_not_found(snap_compare, project):
    app = wizard_app(project)

    async def run_before(pilot):
        for key in OPEN_WIZARD:
            await pilot.press(key)
        pilot.app.screen.query_one("#folder").value = str(project.parent / "nope")
        await pilot.press("enter")

    assert snap(snap_compare, app, run_before)


def test_wizard_config_none(snap_compare, project):
    assert snap(snap_compare, wizard_app(project), press=OPEN_WIZARD + ["enter"])


def test_wizard_config_found(snap_compare, project):
    with_config(project)
    assert snap(snap_compare, wizard_app(project), press=OPEN_WIZARD + ["enter"])


def test_wizard_config_path(snap_compare, project):
    (project.parent.parent / "configs").mkdir()
    app = wizard_app(project)

    async def run_before(pilot):
        for key in OPEN_WIZARD + ["enter", "down", "enter"]:
            await pilot.press(key)
        await pilot.pause()
        field = pilot.app.screen.query_one("#config")
        field.value = str(project.parent.parent / "configs" / "my-project.json")
        field.cursor_position = len(field.value)

    assert snap(snap_compare, app, run_before)


def test_wizard_name(snap_compare, project):
    with_config(project)
    assert snap(snap_compare, wizard_app(project), press=OPEN_WIZARD + ["enter", "enter"])


def test_wizard_name_breaks_rule(snap_compare, project):
    with_config(project)
    app = wizard_app(project)

    async def run_before(pilot):
        for key in OPEN_WIZARD + ["enter", "enter"]:
            await pilot.press(key)
        await pilot.pause()
        field = pilot.app.screen.query_one("#name")
        field.value = "a-name-far-too-long"
        field.cursor_position = len(field.value)
        await pilot.press("enter")

    assert snap(snap_compare, app, run_before)


def test_wizard_name_taken(snap_compare, project):
    engine = FakeEngine(records=[record("my-project", project.parent / "elsewhere")])
    app = wizard_app(project, engine)
    assert snap(snap_compare, app, press=["down", "enter", "enter", "enter", "enter"])


# ── Sandbox settings ──────────────────────────────────────────


def settings_app(project, state="registered", sessions=0):
    engine = FakeEngine(records=[record("my-project", project, state, sessions)],
                        missing_shells=("pwsh",))
    return make_app(engine, project)


def test_settings(snap_compare, project):
    with_config(project)
    assert snap(snap_compare, settings_app(project), press=["s"])


def test_settings_modified(snap_compare, project):
    with_config(project)
    assert snap(snap_compare, settings_app(project), press=["s", "right", "right", "right"])


def test_settings_running(snap_compare, project):
    with_config(project)
    assert snap(snap_compare, settings_app(project, "running", 1), press=["s"])


def test_settings_config_missing(snap_compare, project):
    assert snap(snap_compare, settings_app(project), press=["s"])


def test_settings_config_invalid(snap_compare, project):
    write_config(project, text='{\n  "shell": "cmd",\n  "mounts": [\n')
    assert snap(snap_compare, settings_app(project), press=["s"])


def test_add_mount(snap_compare, project):
    with_config(project)
    assert snap(snap_compare, settings_app(project), press=["s", "a"])


def test_add_mount_error(snap_compare, project):
    with_config(project)
    app = settings_app(project)

    async def run_before(pilot):
        await pilot.press("s", "a")
        await pilot.pause()
        pilot.app.screen.query_one("#source").value = str(ROOT / "missing" / ".gitconfig")
        pilot.app.screen.query_one("#target").value = "config/.gitconfig"
        await pilot.press("enter")

    assert snap(snap_compare, app, run_before)
