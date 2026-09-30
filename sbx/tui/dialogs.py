from __future__ import annotations

from pathlib import Path, PureWindowsPath

from textual.app import ComposeResult
from textual.binding import Binding
from textual.containers import Horizontal, Vertical, VerticalScroll
from textual.screen import ModalScreen
from textual.widgets import Button, Input, Static

LOG_LINES = 200

DIALOG_CSS = """
    align: center middle;
    & > Vertical {
        width: auto;
        min-width: 50;
        max-width: 76;
        height: auto;
        border: round $accent;
        padding: 0 2;
        background: $surface;
    }
    .title { text-style: bold; margin: 1 0; }
    .message { margin: 1 0; }
    .buttons { height: auto; width: auto; margin-bottom: 1; }
    Button { margin-right: 2; }
    .hint { color: $text-muted; margin-bottom: 1; }
    .error { color: $error; margin-bottom: 1; }
"""


class MessageDialog(ModalScreen[None]):
    """A message; Enter or Esc dismisses. With `log_path`, also a View log
    button that opens the log's tail."""

    DEFAULT_CSS = "MessageDialog {" + DIALOG_CSS + "}"

    BINDINGS = [
        Binding("escape", "dismiss_dialog", show=False),
        Binding("left", "app.focus_previous", show=False),
        Binding("right", "app.focus_next", show=False),
    ]

    def __init__(self, message: str, log_path: Path | None = None) -> None:
        super().__init__()
        self.message = message
        self.log_path = log_path

    def compose(self) -> ComposeResult:
        with Vertical():
            yield Static(self.message, classes="message", markup=False)
            with Horizontal(classes="buttons"):
                yield Button("OK", id="ok", compact=True)
                if self.log_path is not None:
                    yield Button("View log", id="view-log", compact=True)
            yield Static("Enter or Esc to dismiss", classes="hint")

    def on_mount(self) -> None:
        self.query_one("#ok").focus()

    def on_button_pressed(self, event: Button.Pressed) -> None:
        event.stop()
        if event.button.id == "view-log":
            self.app.push_screen(LogView(self.log_path))
        else:
            self.dismiss()

    def action_dismiss_dialog(self) -> None:
        self.dismiss()


def log_tail(path: Path, lines: int = LOG_LINES) -> str:
    try:
        text = path.read_text(encoding="utf-8", errors="replace")
    except OSError as e:
        return f"cannot read {path}: {e.strerror or e}"
    return "\n".join(text.splitlines()[-lines:])


class LogView(ModalScreen[None]):
    """The last 200 lines of a log, scrollable; Esc closes."""

    DEFAULT_CSS = """
    LogView {
        align: center middle;
    }
    LogView > Vertical {
        width: 90%;
        height: 90%;
        border: round $accent;
        padding: 0 1;
        background: $surface;
    }
    LogView .title { text-style: bold; }
    LogView VerticalScroll { height: 1fr; }
    LogView .hint { color: $text-muted; }
    """

    BINDINGS = [Binding("escape", "dismiss_log", show=False)]

    def __init__(self, path: Path) -> None:
        super().__init__()
        self.path = path

    def compose(self) -> ComposeResult:
        with Vertical():
            yield Static(f"{self.path} — last {LOG_LINES} lines", classes="title", markup=False)
            with VerticalScroll(id="log"):
                yield Static(log_tail(self.path), markup=False)
            yield Static("↑/↓ scroll  Esc to close", classes="hint")

    def on_mount(self) -> None:
        log = self.query_one("#log", VerticalScroll)
        log.focus()
        log.scroll_end(animate=False)

    def action_dismiss_log(self) -> None:
        self.dismiss()


class WaitOverlay(ModalScreen[None]):
    """A message over the dimmed screen while something outside the TUI
    runs (a UAC prompt) or for a moment before a hand-over. No keys: the
    caller removes it."""

    DEFAULT_CSS = "WaitOverlay {" + DIALOG_CSS + "}"

    def __init__(self, message: str) -> None:
        super().__init__()
        self.message = message

    def compose(self) -> ComposeResult:
        with Vertical():
            yield Static(self.message, classes="message", markup=False)


def target_problem(target: str) -> str | None:
    """Why a mount target is refused, or None."""
    if not target:
        return "Target is required"
    if PureWindowsPath(target).is_absolute() or target.startswith(("/", "\\")) \
            or PureWindowsPath(target).drive:
        return "Target must be a relative path"
    if ".." in PureWindowsPath(target).parts:
        return "Target must not contain .."
    return None


def resolve_source(source: str, project_root: Path) -> Path:
    """Like the config's mount parsing: `~` is the home folder, relative
    paths are under the project folder."""
    if source.startswith("~"):
        return Path(source).expanduser()
    path = Path(source)
    return path if path.is_absolute() else project_root / path


class AddMountDialog(ModalScreen[dict | None]):
    """Source and target for a new mount; dismisses with the mount as it
    goes into the config, or None on Esc. Refuses what the config would."""

    DEFAULT_CSS = "AddMountDialog {" + DIALOG_CSS + """
        & > Vertical { width: 70; }
        .row { height: 1; margin-bottom: 1; }
        .label { width: 8; }
        Input { width: 1fr; }
    }"""

    BINDINGS = [Binding("escape", "cancel", show=False)]

    def __init__(self, project_root: Path, taken_targets: list[str]) -> None:
        super().__init__()
        self.project_root = project_root
        self.taken_targets = taken_targets

    def compose(self) -> ComposeResult:
        with Vertical():
            yield Static("Add mount", classes="title")
            with Horizontal(classes="row"):
                yield Static("Source", classes="label")
                yield Input(id="source", compact=True)
            with Horizontal(classes="row"):
                yield Static("Target", classes="label")
                yield Input(id="target", compact=True)
            yield Static("", id="problem", classes="error", markup=False)
            yield Static("Enter to add  Esc to cancel", classes="hint")

    def on_mount(self) -> None:
        self.query_one("#source").focus()

    def on_input_submitted(self, event: Input.Submitted) -> None:
        event.stop()
        source = self.query_one("#source", Input).value.strip()
        target = self.query_one("#target", Input).value.strip()
        if event.input.id == "source" and not target:
            self.query_one("#target").focus()
            return
        problem = None
        if not source:
            problem = "Source is required"
        elif not resolve_source(source, self.project_root).exists():
            problem = f"Source not found: {resolve_source(source, self.project_root)}"
        else:
            problem = target_problem(target)
            if problem is None and target in self.taken_targets:
                problem = f"Target already mounted: {target}"
        if problem is not None:
            self.query_one("#problem", Static).update(f"! {problem}")
            return
        self.dismiss({"source": source, "target": target})

    def action_cancel(self) -> None:
        self.dismiss(None)
