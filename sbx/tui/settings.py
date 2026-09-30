from __future__ import annotations

from pathlib import Path
from typing import Callable

from rich.text import Text
from textual import work
from textual.app import ComposeResult
from textual.binding import Binding
from textual.containers import Vertical
from textual.message import Message
from textual.widget import Widget
from textual.widgets import Button, Label, ListItem, ListView, Static

from sbx.engine import NetworkPreset, ShellKind
from sbx.tui.base import SbxScreen, header
from sbx.tui.config_doc import ConfigDoc, ConfigInvalid
from sbx.tui.confirm import ConfirmDialog
from sbx.tui.dialogs import AddMountDialog
from sbx.tui.main_screen import state_label

SOURCE_WIDTH = 30


class Cycler(Widget, can_focus=True):
    """`Label    < value >`; ←/→ cycles through the values."""

    DEFAULT_CSS = """
    Cycler { height: 1; padding-left: 2; }
    Cycler:focus { background: $block-cursor-background; color: $block-cursor-foreground; }
    """

    BINDINGS = [
        Binding("left", "cycle(-1)", show=False),
        Binding("right", "cycle(1)", show=False),
        Binding("up", "app.focus_previous", show=False),
        Binding("down", "app.focus_next", show=False),
    ]

    class Changed(Message):
        def __init__(self, cycler: Cycler, value: str) -> None:
            super().__init__()
            self.cycler = cycler
            self.value = value

    def __init__(self, label: str, values: list[str], value: str,
                 marks: dict[str, str] | None = None, id: str | None = None) -> None:
        super().__init__(id=id)
        self.label = label
        self.values = values
        self.value = value
        self.marks = marks or {}

    def render(self) -> Text:
        mark = self.marks.get(self.value, "")
        return Text(f"{self.label:<9}< {self.value} >{mark}")

    def action_cycle(self, step: int) -> None:
        i = self.values.index(self.value) if self.value in self.values else -1
        if i == -1 and step < 0:
            i = 0
        self.value = self.values[(i + step) % len(self.values)]
        self.refresh()
        self.post_message(self.Changed(self, self.value))


class MountItem(ListItem):
    def __init__(self, index: int, mount: dict) -> None:
        source, target = str(mount.get("source", "")), str(mount.get("target", ""))
        super().__init__(Label(f"{source:<{SOURCE_WIDTH}} {target}", markup=False))
        self.index = index


class AddMountItem(ListItem):
    def __init__(self) -> None:
        super().__init__(Label("+ Add mount", markup=False))


class SandboxSettingsScreen(SbxScreen):
    """A sandbox's registration (read-only) and its config file (shell,
    network, mounts), edited in memory until Ctrl+S."""

    DEFAULT_CSS = """
    SandboxSettingsScreen #body { padding: 0 2 0 2; }
    SandboxSettingsScreen .header { margin-bottom: 0; }
    SandboxSettingsScreen .row { padding-left: 2; }
    SandboxSettingsScreen #config-section { height: auto; }
    SandboxSettingsScreen .mounts-head { padding-left: 4; color: $text-muted; }
    SandboxSettingsScreen #mounts { height: auto; padding-left: 4; }
    SandboxSettingsScreen #config-error { margin-top: 1; }
    """

    BINDINGS = [
        Binding("escape", "back", "back", show=False),
        Binding("ctrl+s", "save", "save", show=False),
        Binding("a", "add_mount", "add mount", show=False),
        Binding("delete", "remove_mount", "remove mount", show=False),
    ]

    def __init__(self, record) -> None:
        super().__init__()
        self.record = record
        self.doc: ConfigDoc | None = None
        self.problem: str | None = None
        self._leaving = False

    @property
    def config_path(self) -> Path:
        return Path(self.record.config_path)

    @property
    def modified(self) -> bool:
        return self.doc is not None and self.doc.modified

    @property
    def running(self) -> bool:
        return state_label(self.record) == "running"

    def body(self) -> ComposeResult:
        r = self.record
        yield header(f"Sandbox settings — {r.name}", state_label(r), right_id="state")
        yield Static("Registration", classes="section")
        yield Static(f"Name     {r.name}", classes="row", markup=False)
        yield Static(f"Folder   {r.project_path}", classes="row", markup=False)
        yield Static(f"Config   {r.config_path}", classes="row", markup=False)
        yield Static("Config", id="config-heading", classes="section", markup=False)
        yield Vertical(id="config-section")
        yield Static("", id="config-error", classes="error", markup=False)
        yield Static("! Mount changes apply once all sessions end",
                     id="mount-warning", classes="warning")
        yield Static("←/→ change  a add mount  Del remove mount\nCtrl+S save  Esc to go back",
                     id="keys", classes="hint")
        yield Static("Esc to go back", id="back-hint", classes="hint")

    async def on_mount(self) -> None:
        self.shell_marks = {
            k.value: " (not found)" for k in ShellKind if not self.app.engine.shell_found(k)
        }
        doc, problem = self._load()
        await self._show(doc, problem)

    # ── loading ───────────────────────────────────────────────

    def _load(self) -> tuple[ConfigDoc | None, str | None]:
        try:
            return ConfigDoc.load(self.config_path), None
        except FileNotFoundError:
            return None, f"! Config not found: {self.config_path}"
        except ConfigInvalid as e:
            return None, f"! Config invalid: {e}"
        except OSError as e:
            return None, f"! Config unreadable: {e.strerror or e}"

    async def _show(self, doc: ConfigDoc | None, problem: str | None) -> None:
        self.doc, self.problem = doc, problem
        section = self.query_one("#config-section", Vertical)
        await section.remove_children()
        if doc is not None:
            await section.mount_all([
                Cycler("Shell", [k.value for k in ShellKind], doc.shell,
                       self.shell_marks, id="shell"),
                Cycler("Network", [p.value for p in NetworkPreset], doc.network,
                       id="network"),
                Static("Mounts", classes="row"),
                Static(f"{'source':<{SOURCE_WIDTH}} target", classes="mounts-head"),
                ListView(id="mounts"),
            ])
            await self._fill_mounts()
            self.query_one("#shell").focus()
        self.query_one("#config-error", Static).update(problem or "")
        self._update_chrome()

    async def _fill_mounts(self, highlight: int | None = None) -> None:
        mounts = self.query_one("#mounts", ListView)
        await mounts.clear()
        await mounts.extend(
            [MountItem(i, m) for i, m in enumerate(self.doc.mounts)] + [AddMountItem()]
        )
        mounts.index = min(highlight or 0, len(self.doc.mounts))

    def _update_chrome(self) -> None:
        has_doc = self.doc is not None
        self.query_one("#config-heading", Static).update(
            "Config [modified]" if self.modified else "Config"
        )
        self.query_one("#config-heading").display = has_doc
        self.query_one("#config-section").display = has_doc
        self.query_one("#config-error").display = not has_doc
        self.query_one("#mount-warning").display = has_doc and self.running
        self.query_one("#keys").display = has_doc
        self.query_one("#back-hint").display = not has_doc
        self.query_one("#state", Static).update(state_label(self.record))

    async def refresh_state(self) -> None:
        """New sandbox state; the file re-read unless there are unsaved edits."""
        record = next((r for r in self.app.engine.list() if r.name == self.record.name), None)
        if record is not None:
            self.record = record
        if not self.modified:
            doc, problem = self._load()
            before = self.doc.data if self.doc is not None else None
            after = doc.data if doc is not None else None
            if before != after or problem != self.problem:
                await self._show(doc, problem)
        self._update_chrome()

    # ── editing ───────────────────────────────────────────────

    def on_cycler_changed(self, event: Cycler.Changed) -> None:
        if event.cycler.id == "shell":
            self.doc.shell = event.value
        else:
            self.doc.network = event.value
        self._update_chrome()

    def on_list_view_selected(self, event: ListView.Selected) -> None:
        event.stop()
        if isinstance(event.item, AddMountItem):
            self.action_add_mount()

    @work(exclusive=True, group="dialog")
    async def action_add_mount(self) -> None:
        if self.doc is None:
            return
        mount = await self.app.push_screen_wait(AddMountDialog(
            Path(self.record.project_path),
            [str(m.get("target", "")) for m in self.doc.mounts],
        ))
        if mount is None:
            return
        self.doc.add_mount(mount["source"], mount["target"])
        await self._fill_mounts(highlight=len(self.doc.mounts) - 1)
        self.query_one("#mounts").focus()
        self._update_chrome()

    async def action_remove_mount(self) -> None:
        if self.doc is None:
            return
        mounts = self.query_one("#mounts", ListView)
        item = mounts.highlighted_child
        if not mounts.has_focus or not isinstance(item, MountItem):
            return
        self.doc.remove_mount(item.index)
        await self._fill_mounts(highlight=item.index)
        mounts.focus()
        self._update_chrome()

    def action_save(self) -> bool:
        if self.doc is None:
            return False
        try:
            self.doc.save(self.config_path)
        except OSError as e:
            self.set_status(f"! Save failed: {e.strerror or e}")
            return False
        self.set_status(f"Saved {self.config_path}")
        self._update_chrome()
        return True

    # ── leaving ───────────────────────────────────────────────

    def action_back(self) -> None:
        self.leave()

    def leave(self, then: Callable[[], object] | None = None) -> None:
        """Go back (or `then`), asking first about unsaved changes."""
        then = then or self.app.pop_screen
        if not self.modified:
            then()
            return
        if not self._leaving:
            self._ask_unsaved(then)

    @work(exclusive=True, group="dialog")
    async def _ask_unsaved(self, then: Callable[[], object]) -> None:
        self._leaving = True
        try:
            choice = await self.app.push_screen_wait(ConfirmDialog(
                "Unsaved changes", f"Save changes to {self.config_path}?",
                ["Cancel", "Discard", "Save"],
            ))
        finally:
            self._leaving = False
        if choice == "Discard" or (choice == "Save" and self.action_save()):
            then()


class ToolSettingsScreen(SbxScreen):
    """sbx tool-wide settings: uninstall."""

    DEFAULT_CSS = """
    ToolSettingsScreen #uninstall { margin: 1 0 0 1; }
    """

    BINDINGS = [Binding("escape", "back", "back", show=False)]

    def body(self) -> ComposeResult:
        yield header("Settings")
        yield Button("Uninstall (asks for admin)", id="uninstall", compact=True)
        yield Static("Esc to go back", classes="hint")

    def on_mount(self) -> None:
        self.query_one("#uninstall").focus()

    def action_back(self) -> None:
        self.app.pop_screen()

    def on_button_pressed(self, event: Button.Pressed) -> None:
        event.stop()
        self.uninstall()

    @work(exclusive=True, group="engine")
    async def uninstall(self) -> None:
        app = self.app
        n = len(app.engine.list())
        button = "Uninstall (asks for admin)"
        sandboxes = f"{n} sandbox" + ("" if n == 1 else "es")
        choice = await app.push_screen_wait(ConfirmDialog(
            "Uninstall sbx?",
            f"Unregisters all {sandboxes} and removes the sandbox user.\n"
            "Project files are not touched.",
            ["Cancel", button],
        ))
        if choice != button:
            return
        if await app.attempt(app.engine.uninstall):
            app.go_home()
