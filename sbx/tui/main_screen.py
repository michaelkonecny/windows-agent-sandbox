from __future__ import annotations

import asyncio

from textual import work
from textual.app import ComposeResult
from textual.binding import Binding
from textual.containers import Horizontal
from textual.widgets import Label, ListItem, ListView, Static

from sbx.errors import ElevationCancelled, SandboxError
from sbx.tui.base import CANCELLED, SbxScreen
from sbx.tui.confirm import ConfirmDialog
from sbx.tui.dialogs import MessageDialog, WaitOverlay

# Sentinel for the highlighted row being "+ New sandbox".
NEW = object()

ATTACH_NOTICE = "Sandbox already running — opening another session"
MOUNTS_DIFFER = "! Config mounts changed — they apply once all sessions end"
ATTACH_NOTICE_S = 1.0


def state_label(record) -> str:
    """running or stopped — a registered sandbox that never ran is stopped."""
    return "running" if record.state.value == "running" else "stopped"


def plural(n: int, word: str) -> str:
    return f"{n} {word}" + ("" if n == 1 else "s")


class SandboxItem(ListItem):
    def __init__(self, record) -> None:
        super().__init__(
            Horizontal(
                Label(record.name, classes="name", markup=False),
                Label(state_label(record), classes="state"),
            )
        )
        self.sandbox_name = record.name

    def update_state(self, record) -> None:
        self.query_one(".state", Label).update(state_label(record))


class NewItem(ListItem):
    def __init__(self) -> None:
        super().__init__(Label("+ New sandbox", markup=False))


class MainScreen(SbxScreen):
    """The sandbox list: start, stop, settings, unregister, new."""

    DEFAULT_CSS = """
    MainScreen .section { margin-bottom: 1; }
    MainScreen ListView {
        height: auto;
        max-height: 12;
    }
    MainScreen ListItem > Horizontal { height: 1; }
    MainScreen ListItem .name { width: 1fr; padding-left: 1; }
    MainScreen ListItem .state { width: auto; padding-right: 2; }
    MainScreen ListItem > Label { padding-left: 1; }
    MainScreen #empty { color: $text-muted; padding-left: 1; }
    """

    BINDINGS = [
        Binding("s", "settings", "settings", show=False),
        Binding("x", "stop", "stop", show=False),
        Binding("delete", "unregister", "unregister", show=False),
        Binding("comma", "tool_settings", "tool-wide settings", show=False),
    ]

    def __init__(self, select: str | None = None) -> None:
        super().__init__()
        self.records: dict[str, object] = {}
        self._select = select

    def body(self) -> ComposeResult:
        yield Static("Existing sandboxes", classes="section")
        yield Static("no sandboxes", id="empty")
        yield ListView(id="sandboxes")
        yield Static(
            "Enter to start  s for settings  x to stop  Del to unregister",
            id="keys", classes="hint",
        )
        yield Static(", for sbx tool-wide settings", classes="hint")

    async def on_mount(self) -> None:
        await self.reload(select=self._select)
        self.query_one(ListView).focus()

    # ── list ──────────────────────────────────────────────────

    @property
    def list_view(self) -> ListView:
        return self.query_one("#sandboxes", ListView)

    def highlighted(self):
        """The highlighted sandbox's name, NEW, or None."""
        item = self.list_view.highlighted_child
        if isinstance(item, SandboxItem):
            return item.sandbox_name
        if isinstance(item, NewItem):
            return NEW
        return None

    async def refresh_state(self) -> None:
        await self.reload()

    async def reload(self, select: str | None = None) -> None:
        """Re-read the sandboxes; keep the highlighted row. `select`
        highlights that sandbox instead. When the highlighted sandbox is
        gone, the row at its position (the next sandbox) is highlighted."""
        records = self.app.engine.list()
        self.records = {r.name: r for r in records}
        names = [r.name for r in records]
        lv = self.list_view
        items = list(lv.query(SandboxItem))
        keep = select if select is not None else self.highlighted()
        if not lv.children or names != [i.sandbox_name for i in items]:
            old_index = lv.index
            await lv.clear()
            await lv.extend([SandboxItem(r) for r in records] + [NewItem()])
            if keep is NEW:
                lv.index = len(names)
            elif keep in names:
                lv.index = names.index(keep)
            elif old_index is not None:
                lv.index = min(old_index, max(len(names) - 1, 0))
            else:
                lv.index = 0
        else:
            for item, record in zip(items, records):
                item.update_state(record)
            if select in names:
                lv.index = names.index(select)
        self.query_one("#empty").display = not names
        self.query_one("#keys").display = bool(names)

    def _selected_record(self):
        name = self.highlighted()
        return self.records.get(name) if isinstance(name, str) else None

    # ── actions ───────────────────────────────────────────────

    def on_list_view_selected(self, event: ListView.Selected) -> None:
        event.stop()
        if isinstance(event.item, NewItem):
            from sbx.tui.wizard import FolderStep
            self.app.push_screen(FolderStep())
        elif isinstance(event.item, SandboxItem):
            # Collect from this very key on: the start worker runs a moment
            # later, and keys typed meanwhile would otherwise hit this screen.
            self.app.collect_type_ahead()
            self.start(event.item.sandbox_name)

    def action_settings(self) -> None:
        record = self._selected_record()
        if record is not None:
            from sbx.tui.settings import SandboxSettingsScreen
            self.app.push_screen(SandboxSettingsScreen(record))

    def action_tool_settings(self) -> None:
        from sbx.tui.settings import ToolSettingsScreen
        self.app.push_screen(ToolSettingsScreen())

    @work(exclusive=True, group="engine")
    async def action_stop(self) -> None:
        record = self._selected_record()
        if record is None:
            return
        if await self.app.attempt(self.app.engine.stop, record.name):
            self.set_status(f"Stopped {record.name}")
        await self.reload()

    @work(exclusive=True, group="engine")
    async def action_unregister(self) -> None:
        record = self._selected_record()
        if record is None:
            return
        if state_label(record) == "running":
            message = (f"Ends its {plural(len(record.sessions), 'running session')}, "
                       "then removes its mounts and ACLs.")
        else:
            message = ("Removes the sandbox's mounts and ACLs.\n"
                       "Project files are not touched.")
        button = "Unregister (asks for admin)"
        choice = await self.app.push_screen_wait(
            ConfirmDialog(f"Unregister {record.name}?", message, ["Cancel", button])
        )
        if choice != button:
            return
        if await self.app.attempt(self.app.engine.unregister, record.name):
            self.set_status(f"Unregistered {record.name}")
        await self.reload()

    @work(exclusive=True, group="engine")
    async def start(self, name: str) -> None:
        """All checks (and any mount repair) with the TUI up, then the
        terminal goes to the session until its shell exits."""
        app = self.app
        starting = WaitOverlay(f"Starting {name}…")
        await app.push_screen(starting)   # keeps the screen's bindings off
        try:
            prepared = await app.engine_call(app.engine.prepare_start, name)
        except (ElevationCancelled, SandboxError) as e:
            app.drop_type_ahead()
            await starting.dismiss()
            if isinstance(e, ElevationCancelled):
                self.set_status(CANCELLED)
            else:
                await app.push_screen_wait(MessageDialog(str(e)))
            return
        if prepared.attaching:
            notice = ATTACH_NOTICE
            if prepared.mounts_differ:
                notice += "\n" + MOUNTS_DIFFER
            overlay = WaitOverlay(notice)
            await app.push_screen(overlay)
            await asyncio.sleep(ATTACH_NOTICE_S)
            await overlay.dismiss()
        try:
            code = app.hand_over(prepared)
        except SandboxError as e:
            await starting.dismiss()
            await app.push_screen_wait(MessageDialog(str(e)))
            await self.reload()
            return
        await starting.dismiss()
        await self.reload()
        if code == app.runner_failed:
            await app.push_screen_wait(
                MessageDialog("Sandbox failed to start", log_path=app.runner_log)
            )
        else:
            self.set_status(f"Session ended (exit {code})")
