from __future__ import annotations

from textual.app import ComposeResult
from textual.containers import Horizontal, VerticalScroll
from textual.screen import Screen
from textual.widgets import Static

from sbx.tui.logo import Logo

# Shown whenever a UAC prompt is declined; nothing changed.
CANCELLED = "Cancelled — needs admin approval"


class SbxScreen(Screen):
    """Every full screen: the logo, the screen's body, a status line."""

    DEFAULT_CSS = """
    SbxScreen #body {
        padding: 1 2 0 2;
        height: 1fr;
    }
    SbxScreen #status {
        height: 1;
        padding: 0 2;
        color: $warning;
    }
    SbxScreen .header {
        height: 1;
        margin-bottom: 1;
    }
    SbxScreen .header .title { width: 1fr; text-style: bold; }
    SbxScreen .header .right { width: auto; }
    SbxScreen .section { text-style: bold; margin-top: 1; }
    SbxScreen .hint { color: $text-muted; margin-top: 1; }
    SbxScreen .hint.disabled { color: $text-disabled; }
    SbxScreen .warning { color: $warning; }
    SbxScreen .error { color: $error; }
    """

    def compose(self) -> ComposeResult:
        yield Logo()
        with VerticalScroll(id="body", can_focus=False):
            yield from self.body()
        yield Static("", id="status", markup=False)

    def body(self) -> ComposeResult:
        yield from ()

    status = ""

    def set_status(self, text: str) -> None:
        self.status = text
        self.query_one("#status", Static).update(text)


def header(title: str, right: str = "", right_id: str | None = None) -> Horizontal:
    return Horizontal(
        Static(title, classes="title", markup=False),
        Static(right, classes="right", id=right_id, markup=False),
        classes="header",
    )
