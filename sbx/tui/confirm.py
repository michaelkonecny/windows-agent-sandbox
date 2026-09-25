from __future__ import annotations

from textual.app import ComposeResult
from textual.binding import Binding
from textual.containers import Horizontal, Vertical
from textual.screen import ModalScreen
from textual.widgets import Button, Static

CANCEL = "Cancel"


class ConfirmDialog(ModalScreen[str]):
    """One yes/no dialog for every confirmation. Dismisses with the pressed
    button's label; Esc is Cancel. Cancel is focused on open, so a stray
    Enter never destroys anything."""

    DEFAULT_CSS = """
    ConfirmDialog {
        align: center middle;
    }
    ConfirmDialog > Vertical {
        width: auto;
        min-width: 50;
        max-width: 76;
        height: auto;
        border: round $accent;
        padding: 0 2;
        background: $surface;
    }
    ConfirmDialog .title {
        text-style: bold;
        margin: 1 0;
    }
    ConfirmDialog .buttons {
        height: auto;
        width: auto;
        margin: 1 0;
    }
    ConfirmDialog Button {
        margin-right: 2;
    }
    ConfirmDialog .hint {
        color: $text-muted;
        margin-bottom: 1;
    }
    """

    BINDINGS = [
        Binding("escape", "cancel", show=False),
        Binding("left", "app.focus_previous", show=False),
        Binding("right", "app.focus_next", show=False),
    ]

    def __init__(self, title: str, message: str, buttons: list[str]) -> None:
        super().__init__()
        self.title_text = title
        self.message = message
        self.buttons = [CANCEL] + [b for b in buttons if b != CANCEL]

    def compose(self) -> ComposeResult:
        with Vertical():
            yield Static(self.title_text, classes="title", markup=False)
            yield Static(self.message, classes="message", markup=False)
            with Horizontal(classes="buttons"):
                for label in self.buttons:
                    yield Button(label, compact=True)
            yield Static("Enter to choose  Esc to cancel", classes="hint")

    def on_mount(self) -> None:
        self.query(Button).first().focus()

    def on_button_pressed(self, event: Button.Pressed) -> None:
        event.stop()
        self.dismiss(str(event.button.label))

    def action_cancel(self) -> None:
        self.dismiss(CANCEL)
