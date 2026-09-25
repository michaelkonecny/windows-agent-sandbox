from __future__ import annotations

import asyncio
from pathlib import Path
from typing import Callable

from textual.app import App
from textual.binding import Binding

from sbx.errors import ElevationCancelled, SandboxError
from sbx.tui.base import CANCELLED, SbxScreen
from sbx.tui.dialogs import MessageDialog, WaitOverlay

REFRESH_S = 2.0

WAITING = "Waiting for admin approval…"
REPAIRING = "Repairing mounts — asks for admin"


class SbxApp(App):
    """The sbx TUI. Engine calls that may block (anything that may elevate)
    run off the event loop; a UAC prompt shows the waiting overlay."""

    TITLE = "sbx"
    ENABLE_COMMAND_PALETTE = False
    BINDINGS = [Binding("ctrl+c", "quit_app", "quit", priority=True, show=False)]

    def __init__(
        self,
        engine,
        cwd: Path | None = None,
        attach: Callable | None = None,
    ) -> None:
        """attach(engine, prepared) -> exit code runs a session on this
        terminal; the CLI's by default."""
        super().__init__()
        from sbx.process import RUNNER_FAILED, RUNNER_LOG

        self.engine = engine
        self.cwd = Path(cwd) if cwd is not None else Path.cwd()
        if attach is None:
            from sbx.cli import attach_session as attach
        self._attach = attach
        self.runner_failed = RUNNER_FAILED
        self.runner_log = RUNNER_LOG
        self._wait: WaitOverlay | None = None

    def on_mount(self) -> None:
        self.engine.on_elevate = self._on_elevate
        self.push_screen(self.home_screen())
        self.set_interval(REFRESH_S, self.refresh_state)

    def home_screen(self, select: str | None = None) -> SbxScreen:
        from sbx.tui.main_screen import MainScreen
        from sbx.tui.welcome import WelcomeScreen

        return MainScreen(select) if self.engine.is_installed() else WelcomeScreen()

    async def refresh_state(self) -> None:
        """Every screen showing engine state re-reads it; each keeps its
        focus, inputs and unsaved edits."""
        for screen in list(self.screen_stack):
            refresh = getattr(screen, "refresh_state", None)
            if refresh is not None and screen.is_mounted:
                await refresh()

    # ── engine calls ──────────────────────────────────────────

    def _on_elevate(self, operation: str) -> None:
        """From the engine's worker thread, right before a UAC prompt."""
        message = f"{REPAIRING}\n{WAITING}" if operation == "repair_mounts" else WAITING
        self.call_from_thread(self._show_wait, message)

    def _show_wait(self, message: str) -> None:
        if self._wait is None:
            self._wait = WaitOverlay(message)
            self.push_screen(self._wait)

    async def _hide_wait(self) -> None:
        wait, self._wait = self._wait, None
        if wait is not None and wait.is_active:
            await wait.dismiss()

    async def engine_call(self, fn: Callable, *args):
        """Run a blocking engine call in a thread; the UI stays live."""
        try:
            return await asyncio.to_thread(fn, *args)
        finally:
            await self._hide_wait()

    async def attempt(self, fn: Callable, *args) -> bool:
        """engine_call; a declined UAC prompt or an engine error is shown
        on the current screen. True when the call succeeded."""
        self.last_result = None
        try:
            self.last_result = await self.engine_call(fn, *args)
            return True
        except ElevationCancelled:
            self.set_status(CANCELLED)
        except (SandboxError, OSError) as e:
            await self.push_screen_wait(MessageDialog(str(e)))
        return False

    def set_status(self, text: str) -> None:
        for screen in reversed(self.screen_stack):
            if isinstance(screen, SbxScreen):
                screen.set_status(text)
                return

    def hand_over(self, prepared) -> int:
        """The terminal goes to a new session until its shell exits."""
        with self.suspend():
            return self._attach(self.engine, prepared)

    # ── navigation ────────────────────────────────────────────

    def go_home(self, select: str | None = None) -> None:
        """Back to the bottom screen, swapped for Welcome or Main as the
        install state now says; `select` highlights that sandbox. Not
        awaited: callers are often workers of a screen this removes."""
        from sbx.tui.main_screen import MainScreen

        while len(self.screen_stack) > 2:
            self.pop_screen()
        base = self.screen_stack[-1]
        if isinstance(base, MainScreen) and self.engine.is_installed():
            base.call_later(base.reload, select)
        else:
            self.switch_screen(self.home_screen(select))

    def action_quit_app(self) -> None:
        from sbx.tui.settings import SandboxSettingsScreen

        for screen in reversed(self.screen_stack):
            if isinstance(screen, SandboxSettingsScreen) and screen.modified:
                screen.leave(then=self.exit)
                return
        self.exit()
