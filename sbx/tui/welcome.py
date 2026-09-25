from __future__ import annotations

from textual import work
from textual.app import ComposeResult
from textual.widgets import Button, Static

from sbx.tui.base import SbxScreen
from sbx.tui.dialogs import MessageDialog


class WelcomeScreen(SbxScreen):
    """sbx isn't installed: the one thing to do is install it."""

    DEFAULT_CSS = """
    WelcomeScreen #install { margin: 1 0 0 1; }
    """

    def body(self) -> ComposeResult:
        yield Button("Install (asks for admin)", id="install", compact=True)
        yield Static("Ctrl+C to exit", classes="hint")

    def on_mount(self) -> None:
        self.query_one("#install").focus()

    def on_button_pressed(self, event: Button.Pressed) -> None:
        event.stop()
        self.install()

    @work(exclusive=True, group="engine")
    async def install(self) -> None:
        app = self.app
        if not await app.attempt(app.engine.install):
            return
        warnings = (app.last_result or {}).get("warnings", [])
        if warnings:
            await app.push_screen_wait(MessageDialog("\n".join(warnings)))
        app.go_home()
