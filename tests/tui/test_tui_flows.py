"""TUI flows: Pilot tests against a fake engine — every key binding, screen
transition, dialog and engine call in the TUI spec."""
from __future__ import annotations

import json

from conftest import SIZE, make_app, write_config
from fake_engine import FakeEngine, record
from sbx.errors import ElevationCancelled, SandboxError
from sbx.tui.confirm import ConfirmDialog
from sbx.tui.dialogs import AddMountDialog, LogView, MessageDialog, WaitOverlay
from sbx.tui.main_screen import MainScreen
from sbx.tui.settings import SandboxSettingsScreen, ToolSettingsScreen
from sbx.tui.welcome import WelcomeScreen
from sbx.tui.wizard import ConfigChoiceStep, ConfigPathStep, FolderStep, NameStep


# A Button ignores presses during its 0.2 s "active" effect.
BUTTON_DEBOUNCE_S = 0.3


async def settle(pilot) -> None:
    """Let workers (engine calls in threads) finish and the screen redraw."""
    await pilot.app.workers.wait_for_complete()
    await pilot.pause()


async def wait_for(pilot, screen_type) -> None:
    """Until a screen of that type is on top — for overlays shown while an
    engine call is still running."""
    for _ in range(100):
        if isinstance(pilot.app.screen, screen_type):
            return
        await pilot.pause(0.02)
    raise AssertionError(f"{screen_type.__name__} never showed; on {pilot.app.screen}")


async def wait_for_text(pilot, text: str) -> None:
    """Until the top screen shows `text` — overlays stack during a start."""
    for _ in range(100):
        if text in text_of(pilot.app.screen):
            return
        await pilot.pause(0.02)
    raise AssertionError(f"{text!r} never showed; on {pilot.app.screen}")


def text_of(screen) -> str:
    """Every visible Static/Label text on a screen, joined — what the user reads."""
    from textual.widgets import Static
    return "\n".join(str(w.render()) for w in screen.query(Static) if w.display)


def rows(screen) -> list[str]:
    from textual.widgets import Label, ListView
    lv = screen.query_one("#sandboxes", ListView)
    return [" ".join(str(l.render()) for l in item.query(Label)) for item in lv.children]


async def type_into(pilot, selector: str, text: str) -> None:
    field = pilot.app.screen.query_one(selector)
    field.value = ""
    field.focus()
    await pilot.press(*text)
    await pilot.pause()


# ── Welcome and tool-wide settings ────────────────────────────


async def test_f1_install_goes_to_main(tmp_path):
    engine = FakeEngine(installed=False)
    app = make_app(engine, tmp_path)
    async with app.run_test(size=SIZE) as pilot:
        assert isinstance(app.screen, WelcomeScreen)
        await pilot.press("enter")
        await settle(pilot)
        assert engine.called("install") == [()]
        assert isinstance(app.screen, MainScreen)


async def test_f2_install_warnings_dialog(tmp_path):
    engine = FakeEngine(installed=False)
    engine.install_warnings = ["shell not found: pwsh (pwsh.exe)"]
    app = make_app(engine, tmp_path)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("enter")
        await wait_for(pilot, MessageDialog)
        assert "shell not found: pwsh" in text_of(app.screen)
        await pilot.press("enter")
        await settle(pilot)
        assert isinstance(app.screen, MainScreen)


async def test_f3_install_cancelled_stays_and_retries(tmp_path):
    engine = FakeEngine(installed=False)
    engine.fail["install"] = ElevationCancelled("cancelled")
    app = make_app(engine, tmp_path)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("enter")
        await settle(pilot)
        assert isinstance(app.screen, WelcomeScreen)
        assert app.screen.status == "Cancelled — needs admin approval"
        del engine.fail["install"]
        await pilot.pause(BUTTON_DEBOUNCE_S)
        await pilot.press("enter")
        await settle(pilot)
        assert len(engine.called("install")) == 2
        assert isinstance(app.screen, MainScreen)


async def test_f3_waiting_overlay_while_uac_open(tmp_path):
    engine = FakeEngine(installed=False)
    engine.hold.clear()
    app = make_app(engine, tmp_path)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("enter")
        await wait_for(pilot, WaitOverlay)
        assert "Waiting for admin approval…" in text_of(app.screen)
        engine.hold.set()
        await settle(pilot)
        assert isinstance(app.screen, MainScreen)


async def test_f4_tool_settings_and_back(tmp_path):
    app = make_app(FakeEngine(), tmp_path)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("comma")
        assert isinstance(app.screen, ToolSettingsScreen)
        await pilot.press("escape")
        assert isinstance(app.screen, MainScreen)


async def test_f5_uninstall_confirm(tmp_path, project):
    engine = FakeEngine(records=[record("a", project)])
    app = make_app(engine, tmp_path)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("comma", "enter")
        await wait_for(pilot, ConfirmDialog)
        assert "Unregisters all 1 sandbox and removes" in text_of(app.screen)
        await pilot.press("enter")   # Cancel is focused
        await settle(pilot)
        assert engine.called("uninstall") == []
        assert isinstance(app.screen, ToolSettingsScreen)
        await pilot.pause(BUTTON_DEBOUNCE_S)
        await pilot.press("enter")
        await wait_for(pilot, ConfirmDialog)
        await pilot.press("right", "enter")
        await settle(pilot)
        assert engine.called("uninstall") == [()]
        assert isinstance(app.screen, WelcomeScreen)


# ── Main screen ───────────────────────────────────────────────


async def test_f6_list_and_empty(tmp_path, project):
    engine = FakeEngine(records=[record("a", project, "running", 1),
                                 record("b", project / "x", "registered")])
    app = make_app(engine, tmp_path)
    async with app.run_test(size=SIZE) as pilot:
        assert rows(app.screen) == ["a running", "b stopped", "+ New sandbox"]
        assert not app.screen.query_one("#empty").display
    app = make_app(FakeEngine(), tmp_path)
    async with app.run_test(size=SIZE) as pilot:
        assert rows(app.screen) == ["+ New sandbox"]
        assert app.screen.query_one("#empty").display
        assert not app.screen.query_one("#keys").display


async def test_f7_refresh_picks_up_changes(tmp_path, project):
    engine = FakeEngine(records=[record("a", project), record("b", project / "b")])
    app = make_app(engine, tmp_path)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("down")
        assert app.screen.highlighted() == "b"
        engine.records.insert(0, record("z", project / "z"))
        engine.set_state("b", "running", 1)
        await app.refresh_state()
        await pilot.pause()
        assert rows(app.screen) == ["z stopped", "a stopped", "b running", "+ New sandbox"]
        assert app.screen.highlighted() == "b"


async def test_f8_start_hands_over_and_reports_exit(tmp_path, project, attach):
    engine = FakeEngine(records=[record("a", project)])
    attach.code = 3
    app = make_app(engine, tmp_path, attach)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("enter")
        await settle(pilot)
        assert engine.called("prepare_start") == [("a",)]
        assert [p.record.name for p in attach.prepared] == ["a"]
        assert app.suspended == 1
        assert app.screen.status == "Session ended (exit 3)"


async def test_f9_start_refusal_dialog(tmp_path, project, attach):
    engine = FakeEngine(records=[record("a", project)])
    engine.fail["prepare_start"] = SandboxError("shell not found: pwsh")
    app = make_app(engine, tmp_path, attach)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("enter")
        await wait_for(pilot, MessageDialog)
        assert "shell not found: pwsh" in text_of(app.screen)
        await pilot.press("escape")
        await settle(pilot)
        assert isinstance(app.screen, MainScreen)
        assert attach.prepared == []


async def test_f10_runner_failure_and_log(tmp_path, project, attach):
    from sbx.process import RUNNER_FAILED
    log = tmp_path / "runner.log"
    log.write_text("\n".join(f"line {i}" for i in range(300)), encoding="utf-8")
    engine = FakeEngine(records=[record("a", project)])
    attach.code = RUNNER_FAILED
    app = make_app(engine, tmp_path, attach)
    app.runner_log = log
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("enter")
        await wait_for(pilot, MessageDialog)
        assert "Sandbox failed to start" in text_of(app.screen)
        await pilot.press("right", "enter")
        await wait_for(pilot, LogView)
        shown = text_of(app.screen).splitlines()
        assert "line 100" in shown and "line 299" in shown and "line 99" not in shown
        await pilot.press("escape")
        await pilot.pause()
        assert isinstance(app.screen, MessageDialog)


async def test_f11_attach_notice(tmp_path, project, attach, monkeypatch):
    import sbx.tui.main_screen as ms
    monkeypatch.setattr(ms, "ATTACH_NOTICE_S", 0.5)
    engine = FakeEngine(records=[record("a", project, "running", 1)])
    engine.mounts_differ = True
    app = make_app(engine, tmp_path, attach)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("enter")
        await wait_for_text(pilot, "Sandbox already running")
        shown = text_of(app.screen)
        assert "Sandbox already running — opening another session" in shown
        assert "mounts changed" in shown
        assert attach.prepared == []
        await settle(pilot)
        assert len(attach.prepared) == 1


async def test_f12_start_repair_overlay_and_cancel(tmp_path, project, attach):
    engine = FakeEngine(records=[record("a", project)])
    engine.repair = True
    engine.hold.clear()
    app = make_app(engine, tmp_path, attach)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("enter")
        await wait_for_text(pilot, "Repairing mounts — asks for admin")
        engine.fail["prepare_start"] = ElevationCancelled("cancelled")
        engine.hold.set()
        await settle(pilot)
        assert isinstance(app.screen, MainScreen)
        assert app.screen.status == "Cancelled — needs admin approval"
        assert attach.prepared == []


async def test_f13_stop(tmp_path, project):
    engine = FakeEngine(records=[record("a", project, "running", 1)])
    app = make_app(engine, tmp_path)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("x")
        await settle(pilot)
        assert engine.called("stop") == [("a",)]
        assert rows(app.screen)[0] == "a stopped"


async def test_f14_unregister_stopped_focuses_next(tmp_path, project):
    engine = FakeEngine(records=[record("a", project), record("b", project / "b"),
                                 record("c", project / "c")])
    app = make_app(engine, tmp_path)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("down", "delete")
        await wait_for(pilot, ConfirmDialog)
        shown = text_of(app.screen)
        assert "Unregister b?" in shown and "Project files are not touched." in shown
        await pilot.press("right", "enter")
        await settle(pilot)
        assert engine.called("unregister") == [("b",)]
        assert app.screen.highlighted() == "c"


async def test_f15_unregister_running_wording(tmp_path, project):
    engine = FakeEngine(records=[record("a", project, "running", 2)])
    app = make_app(engine, tmp_path)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("delete")
        await wait_for(pilot, ConfirmDialog)
        assert ("Ends its 2 running sessions, then removes its mounts and ACLs."
                in text_of(app.screen))
        await pilot.press("escape")
        await settle(pilot)
        assert engine.called("unregister") == []


async def test_f16_settings_and_new(tmp_path, project):
    write_config(project)
    engine = FakeEngine(records=[record("a", project)])
    app = make_app(engine, tmp_path)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("s")
        await pilot.pause()
        assert isinstance(app.screen, SandboxSettingsScreen)
        await pilot.press("escape")
        await pilot.press("down", "enter")
        await pilot.pause()
        assert isinstance(app.screen, FolderStep)


async def test_f17_ctrl_c_quits(tmp_path):
    app = make_app(FakeEngine(), tmp_path)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("ctrl+c")
        await pilot.pause()
        assert app.exited


# ── New sandbox wizard ────────────────────────────────────────


async def open_wizard(pilot) -> None:
    for _ in pilot.app.engine.records:   # "+ New sandbox" is last
        await pilot.press("down")
    await pilot.press("enter")
    await pilot.pause()
    assert isinstance(pilot.app.screen, FolderStep)


async def test_f18_folder_prefilled_and_not_found(tmp_path, project):
    app = make_app(FakeEngine(), project)
    async with app.run_test(size=SIZE) as pilot:
        await open_wizard(pilot)
        assert app.screen.query_one("#folder").value == str(project)
        await type_into(pilot, "#folder", "nope")
        await pilot.press("enter")
        await pilot.pause()
        assert isinstance(app.screen, FolderStep)
        assert "! Folder not found" in text_of(app.screen)


async def test_f19_folder_with_sandbox_blocks_enter(tmp_path, project):
    engine = FakeEngine(records=[record("my-project", project)])
    app = make_app(engine, project)
    async with app.run_test(size=SIZE) as pilot:
        await open_wizard(pilot)
        assert "! This folder already has a sandbox: my-project" in text_of(app.screen)
        assert app.screen.query_one("#hint").has_class("disabled")
        await pilot.press("enter")
        await pilot.pause()
        assert isinstance(app.screen, FolderStep)


async def test_f20_initialize_and_register(tmp_path, project):
    engine = FakeEngine(records=[record("zzz", project / "other")])
    app = make_app(engine, project)
    async with app.run_test(size=SIZE) as pilot:
        await open_wizard(pilot)
        await pilot.press("enter")
        await pilot.pause()
        assert isinstance(app.screen, ConfigChoiceStep)
        assert f"No .sandbox/config.json in {project}" in text_of(app.screen)
        await pilot.press("enter")          # Initialize a new config
        await pilot.pause()
        assert isinstance(app.screen, NameStep)
        assert app.screen.query_one("#name").value == "my-project"
        assert not (project / ".sandbox").exists()
        await pilot.press("enter")
        await settle(pilot)
        assert engine.called("init") == [(project,)]
        assert engine.called("register") == [(project, None, "my-project")]
        assert (project / ".sandbox" / "config.json").is_file()
        assert isinstance(app.screen, MainScreen)
        assert app.screen.highlighted() == "my-project"


async def test_f21_initialize_then_failed_register_leaves_nothing(tmp_path, project):
    engine = FakeEngine()
    engine.fail["register"] = ElevationCancelled("cancelled")
    app = make_app(engine, project)
    async with app.run_test(size=SIZE) as pilot:
        await open_wizard(pilot)
        await pilot.press("enter")
        await pilot.pause()
        await pilot.press("enter")
        await pilot.pause()
        await pilot.press("enter")
        await settle(pilot)
        assert isinstance(app.screen, NameStep)
        assert app.screen.status == "Cancelled — needs admin approval"
        assert not (project / ".sandbox").exists()
        engine.fail["register"] = SandboxError("mount failed")
        await pilot.press("enter")
        await wait_for(pilot, MessageDialog)
        assert not (project / ".sandbox").exists()


async def test_f22_use_found_config(tmp_path, project):
    config = write_config(project)
    engine = FakeEngine()
    app = make_app(engine, project)
    async with app.run_test(size=SIZE) as pilot:
        await open_wizard(pilot)
        await pilot.press("enter")
        await pilot.pause()
        assert f"Found {config}" in text_of(app.screen)
        await pilot.press("enter")
        await pilot.pause()
        assert isinstance(app.screen, NameStep)
        assert f"Config  {config}" in text_of(app.screen)
        await pilot.press("enter")
        await settle(pilot)
        assert engine.called("init") == []
        assert engine.called("register") == [(project, None, "my-project")]


async def test_f23_config_from_other_path(tmp_path, project):
    other = tmp_path / "configs" / "c.json"
    other.parent.mkdir()
    other.write_text("{}", encoding="utf-8")
    engine = FakeEngine()
    app = make_app(engine, project)
    async with app.run_test(size=SIZE) as pilot:
        await open_wizard(pilot)
        await pilot.press("enter")
        await pilot.pause()
        await pilot.press("down", "enter")
        await pilot.pause()
        assert isinstance(app.screen, ConfigPathStep)
        await type_into(pilot, "#config", str(tmp_path / "missing.json"))
        await pilot.press("enter")
        await pilot.pause()
        assert "! Config not found" in text_of(app.screen)
        await type_into(pilot, "#config", str(other))
        await pilot.press("enter")
        await pilot.pause()
        assert isinstance(app.screen, NameStep)
        await pilot.press("enter")
        await settle(pilot)
        assert engine.called("register") == [(project, other.resolve(), "my-project")]


async def test_f24_name_taken(tmp_path, project):
    engine = FakeEngine(records=[record("my-project", tmp_path / "elsewhere")])
    app = make_app(engine, project)
    async with app.run_test(size=SIZE) as pilot:
        await open_wizard(pilot)
        await pilot.press("enter")
        await pilot.pause()
        await pilot.press("enter")
        await pilot.pause()
        await pilot.press("enter")
        await pilot.pause()
        assert "! A sandbox named my-project already exists" in text_of(app.screen)
        assert engine.called("register") == []


async def test_f25_escape_walks_back(tmp_path, project):
    app = make_app(FakeEngine(), project)
    async with app.run_test(size=SIZE) as pilot:
        await open_wizard(pilot)
        await pilot.press("enter")
        await pilot.pause()
        await pilot.press("enter")
        await pilot.pause()
        assert isinstance(app.screen, NameStep)
        await pilot.press("escape")
        assert isinstance(app.screen, ConfigChoiceStep)
        await pilot.press("escape")
        assert isinstance(app.screen, FolderStep)
        await pilot.press("escape")
        assert isinstance(app.screen, MainScreen)
        assert not (project / ".sandbox").exists()


# ── Sandbox settings ──────────────────────────────────────────


async def open_settings(pilot):
    await pilot.press("s")
    await pilot.pause()
    assert isinstance(pilot.app.screen, SandboxSettingsScreen)
    return pilot.app.screen


def settings_app(tmp_path, project, state="registered", sessions=0):
    data = {"mounts": [{"source": ".", "target": "repo"}], "shell": "git-bash",
            "network": "claude-api-only", "custom": {"keep": True}}
    path = write_config(project, data)
    engine = FakeEngine(records=[record("my-project", project, state, sessions)],
                        missing_shells=("pwsh",))
    return make_app(engine, tmp_path), engine, path


async def test_f26_shows_registration_and_config(tmp_path, project):
    app, _, path = settings_app(tmp_path, project)
    async with app.run_test(size=SIZE) as pilot:
        screen = await open_settings(pilot)
        shown = text_of(screen)
        for line in ("Name     my-project", f"Folder   {project}", f"Config   {path}"):
            assert line in shown
        assert str(screen.query_one("#shell").render()) == "Shell    < git-bash >"
        assert str(screen.query_one("#network").render()) == "Network  < claude-api-only >"
        mounts = [str(l.render()) for l in screen.query("#mounts Label")]
        assert mounts[0].split() == [".", "repo"] and mounts[-1] == "+ Add mount"


async def test_f27_shell_cycles_and_marks_not_found(tmp_path, project):
    app, _, _ = settings_app(tmp_path, project)
    async with app.run_test(size=SIZE) as pilot:
        screen = await open_settings(pilot)
        seen = []
        for _ in range(4):
            await pilot.press("right")
            seen.append(str(screen.query_one("#shell").render()))
        assert seen == ["Shell    < cmd >", "Shell    < powershell >",
                        "Shell    < pwsh > (not found)", "Shell    < git-bash >"]
        assert "Config [modified]" not in text_of(screen)  # back to the saved value
        await pilot.press("left")
        assert screen.doc.shell == "pwsh"
        assert "Config [modified]" in text_of(screen)


async def test_f28_network_cycles(tmp_path, project):
    app, _, _ = settings_app(tmp_path, project)
    async with app.run_test(size=SIZE) as pilot:
        screen = await open_settings(pilot)
        await pilot.press("down", "right")
        assert screen.doc.network == "all"
        await pilot.press("right")
        assert screen.doc.network == "none"


async def test_f29_add_mount_validates(tmp_path, project):
    (project / "data").mkdir()
    app, _, _ = settings_app(tmp_path, project)
    async with app.run_test(size=SIZE) as pilot:
        screen = await open_settings(pilot)
        await pilot.press("a")
        await wait_for(pilot, AddMountDialog)
        dialog = app.screen
        for source, target, problem in [
            ("nope", "x", "! Source not found"),
            ("data", "C:\\abs", "! Target must be a relative path"),
            ("data", "/abs", "! Target must be a relative path"),
            ("data", "a\\..\\b", "! Target must not contain .."),
            ("data", "repo", "! Target already mounted: repo"),
        ]:
            await type_into(pilot, "#source", source)
            await type_into(pilot, "#target", target)
            await pilot.press("enter")
            await pilot.pause()
            assert problem in text_of(dialog), (source, target)
        await type_into(pilot, "#target", "data")
        await pilot.press("enter")
        await settle(pilot)
        assert app.screen is screen
        assert screen.doc.mounts[-1] == {"source": "data", "target": "data"}
        assert "Config [modified]" in text_of(screen)


async def test_f30_remove_mount(tmp_path, project):
    app, _, _ = settings_app(tmp_path, project)
    async with app.run_test(size=SIZE) as pilot:
        screen = await open_settings(pilot)
        await pilot.press("down", "down", "delete")
        await pilot.pause()
        assert screen.doc.mounts == []
        assert "Config [modified]" in text_of(screen)


async def test_f31_save_keeps_unknown_keys(tmp_path, project):
    app, _, path = settings_app(tmp_path, project)
    async with app.run_test(size=SIZE) as pilot:
        screen = await open_settings(pilot)
        await pilot.press("right", "ctrl+s")
        await pilot.pause()
        saved = path.read_text(encoding="utf-8")
        assert json.loads(saved) == {
            "mounts": [{"source": ".", "target": "repo"}], "shell": "cmd",
            "network": "claude-api-only", "custom": {"keep": True},
        }
        assert '\n  "shell": "cmd"' in saved
        assert "Config [modified]" not in text_of(screen)


async def test_f32_unsaved_confirm_on_escape(tmp_path, project):
    app, _, path = settings_app(tmp_path, project)
    before = path.read_text(encoding="utf-8")
    async with app.run_test(size=SIZE) as pilot:
        screen = await open_settings(pilot)
        await pilot.press("right", "escape")
        await wait_for(pilot, ConfirmDialog)
        assert f"Save changes to {path}?" in text_of(app.screen)
        await pilot.press("enter")                       # Cancel
        await settle(pilot)
        assert app.screen is screen
        await pilot.press("escape")
        await wait_for(pilot, ConfirmDialog)
        await pilot.press("right", "enter")              # Discard
        await settle(pilot)
        assert isinstance(app.screen, MainScreen)
        assert path.read_text(encoding="utf-8") == before
        await open_settings(pilot)
        await pilot.press("right", "escape")
        await wait_for(pilot, ConfirmDialog)
        await pilot.press("right", "right", "enter")     # Save
        await settle(pilot)
        assert isinstance(app.screen, MainScreen)
        assert json.loads(path.read_text(encoding="utf-8"))["shell"] == "cmd"


async def test_f33_ctrl_c_with_unsaved_changes(tmp_path, project):
    app, _, _ = settings_app(tmp_path, project)
    async with app.run_test(size=SIZE) as pilot:
        await open_settings(pilot)
        await pilot.press("right", "ctrl+c")
        await wait_for(pilot, ConfirmDialog)
        assert not app.exited
        await pilot.press("right", "enter")              # Discard
        await settle(pilot)
        assert app.exited


async def test_f34_missing_config_then_restored(tmp_path, project):
    app, _, path = settings_app(tmp_path, project)
    data = path.read_text(encoding="utf-8")
    path.unlink()
    async with app.run_test(size=SIZE) as pilot:
        screen = await open_settings(pilot)
        assert f"! Config not found: {path}" in text_of(screen)
        assert not screen.query_one("#config-section").display
        path.write_text(data, encoding="utf-8")
        await app.refresh_state()
        await pilot.pause()
        assert screen.query_one("#config-section").display
        assert screen.doc.shell == "git-bash"


async def test_f35_invalid_config(tmp_path, project):
    app, _, path = settings_app(tmp_path, project)
    path.write_text('{"shell": ', encoding="utf-8")
    async with app.run_test(size=SIZE) as pilot:
        screen = await open_settings(pilot)
        assert "! Config invalid: Expecting value (line 1, column 11)" in text_of(screen)
        assert not screen.query_one("#config-section").display


async def test_f36_running_sandbox_warns_about_mounts(tmp_path, project):
    app, _, _ = settings_app(tmp_path, project, state="running", sessions=1)
    async with app.run_test(size=SIZE) as pilot:
        screen = await open_settings(pilot)
        assert str(screen.query_one("#state").render()) == "running"
        assert screen.query_one("#mount-warning").display


# ── Confirm dialog ────────────────────────────────────────────


async def test_f37_confirm_keys():
    from conftest import SIZE as size
    from textual.app import App

    results = []

    class Host(App):
        def on_mount(self):
            self.push_screen(ConfirmDialog("T?", "m", ["Cancel", "A", "B"]), results.append)

    app = Host()
    async with app.run_test(size=size) as pilot:
        await pilot.pause()
        dialog = app.screen
        assert str(dialog.focused.label) == "Cancel"
        await pilot.press("right")
        assert str(dialog.focused.label) == "A"
        await pilot.press("tab")
        assert str(dialog.focused.label) == "B"
        await pilot.press("left")
        assert str(dialog.focused.label) == "A"
        await pilot.press("escape")
        await pilot.pause()
    assert results == ["Cancel"]


# ── Type-ahead ────────────────────────────────────────────────


async def test_f38_type_ahead_goes_to_the_shell(tmp_path, project, attach):
    engine = FakeEngine(records=[record("a", project)])
    engine.hold.clear()                      # start checks still running
    app = make_app(engine, tmp_path, attach)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("enter")
        await wait_for(pilot, WaitOverlay)
        assert "Starting a…" in text_of(app.screen)
        await pilot.press("l", "s", "space", "x", "enter", "up", "delete")
        await pilot.pause()
        assert engine.called("stop") == [] and engine.called("unregister") == []
        engine.hold.set()
        await settle(pilot)
        assert attach.type_ahead == [b"ls x\r\x1b[A\x1b[3~"]
        assert isinstance(app.screen, MainScreen)


async def test_f39_refused_start_discards_type_ahead(tmp_path, project, attach):
    engine = FakeEngine(records=[record("a", project)])
    engine.fail["prepare_start"] = SandboxError("shell not found: pwsh")
    engine.hold.clear()
    app = make_app(engine, tmp_path, attach)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("enter")
        await wait_for(pilot, WaitOverlay)
        await pilot.press("x", "y")
        engine.hold.set()
        await wait_for(pilot, MessageDialog)
        await pilot.press("enter")           # dismisses the dialog
        await settle(pilot)
        assert isinstance(app.screen, MainScreen)
        assert attach.prepared == [] and engine.called("stop") == []
        assert app._type_ahead is None


# ── Sandbox names ─────────────────────────────────────────────


async def test_f41_name_rules(tmp_path):
    """F41: a name breaking a rule → warning naming it, no register; the
    folder-name prefill is checked on Enter; a fixed name registers."""
    project = tmp_path / "a-folder-name-too-long"
    project.mkdir()
    engine = FakeEngine()
    app = make_app(engine, project)
    async with app.run_test(size=SIZE) as pilot:
        await open_wizard(pilot)
        await pilot.press("enter")          # folder → config choice
        await pilot.pause()
        await pilot.press("enter")          # Initialize
        await pilot.pause()
        assert isinstance(app.screen, NameStep)
        await pilot.press("enter")          # the prefilled folder name
        await pilot.pause()
        assert "at most 16 characters" in text_of(app.screen)
        for bad, rule in (("x" * 17, "at most 16 characters"),
                          ("bad name", "letters, digits"),
                          (".hidden", "start or end")):
            await type_into(pilot, "#name", bad)
            await pilot.press("enter")
            await pilot.pause()
            assert rule in text_of(app.screen), bad
            assert "--name" not in text_of(app.screen)
        assert engine.called("register") == []
        await type_into(pilot, "#name", "short-name")
        await pilot.press("enter")
        await settle(pilot)
        assert engine.called("register") == [(project, None, "short-name")]


async def test_f38_keys_right_after_enter_are_kept(tmp_path, project, attach):
    """F38: keys typed in the same burst as Enter — before the start worker
    runs — still reach the shell, first ones included."""
    engine = FakeEngine(records=[record("a", project)])
    engine.hold.clear()
    app = make_app(engine, tmp_path, attach)
    async with app.run_test(size=SIZE) as pilot:
        await pilot.press("enter", "e", "c", "h", "o")
        await wait_for(pilot, WaitOverlay)
        engine.hold.set()
        await settle(pilot)
        assert attach.type_ahead == [b"echo"]
