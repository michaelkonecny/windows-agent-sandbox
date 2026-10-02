"""New sandbox: pick a folder, provide a config, name it, register."""
from __future__ import annotations

import shutil
from dataclasses import dataclass, replace
from pathlib import Path

from textual import work
from textual.app import ComposeResult
from textual.binding import Binding
from textual.containers import Horizontal
from textual.widgets import Input, OptionList, Static

from sbx.tui.base import SbxScreen, header

CONFIG_DIR = ".sandbox"
CONFIG_FILE = "config.json"


@dataclass(frozen=True)
class Draft:
    """What the wizard has gathered so far."""
    folder: Path
    config: Path | None = None
    initialize: bool = False   # write the default config right before register

    @property
    def default_config(self) -> Path:
        return self.folder / CONFIG_DIR / CONFIG_FILE


class WizardStep(SbxScreen):
    DEFAULT_CSS = """
    WizardStep .field { height: 1; }
    WizardStep .field .label { width: 8; }
    WizardStep .field Input { width: 1fr; margin-right: 4; }
    WizardStep .line { margin-top: 1; }
    WizardStep OptionList { height: auto; margin-top: 1; border: none; }
    """

    BINDINGS = [Binding("escape", "back", "back", show=False)]

    def action_back(self) -> None:
        self.app.pop_screen()

    def resolve(self, text: str) -> Path:
        return (self.app.cwd / Path(text.strip()).expanduser()).resolve()

    def field(self, label: str, value: str, input_id: str) -> Horizontal:
        return Horizontal(
            Static(label, classes="label"),
            Input(value=value, id=input_id, compact=True),
            classes="field",
        )


class FolderStep(WizardStep):
    """1/3 — the project folder."""

    blocked = False  # the folder already has a sandbox: Enter does nothing

    def body(self) -> ComposeResult:
        yield header("New sandbox — Project folder", "1/3")
        yield self.field("Folder", str(self.app.cwd), "folder")
        yield Static("", id="warning", classes="warning line", markup=False)
        yield Static("Enter to continue  Esc to go back", id="hint", classes="hint")

    def on_mount(self) -> None:
        self.query_one("#folder").focus()
        self._check_existing(self.query_one("#folder", Input).value)

    def _existing(self, folder: Path):
        return next(
            (r for r in self.app.engine.list() if Path(r.project_path) == folder), None,
        )

    def _check_existing(self, text: str) -> None:
        existing = self._existing(self.resolve(text)) if text.strip() else None
        warning = self.query_one("#warning", Static)
        warning.update(
            f"! This folder already has a sandbox: {existing.name}" if existing else ""
        )
        self.query_one("#hint").set_class(existing is not None, "disabled")
        self.blocked = existing is not None

    def on_input_changed(self, event: Input.Changed) -> None:
        self._check_existing(event.value)

    def on_input_submitted(self, event: Input.Submitted) -> None:
        event.stop()
        if self.blocked or not event.value.strip():
            return
        folder = self.resolve(event.value)
        if not folder.is_dir():
            self.query_one("#warning", Static).update("! Folder not found")
            return
        draft = Draft(folder=folder)
        found = draft.default_config.is_file()
        self.app.push_screen(ConfigChoiceStep(draft, found))


class ConfigChoiceStep(WizardStep):
    """2/3 — use the folder's config, initialize one, or pick another path."""

    INITIALIZE = "Initialize a new config"
    USE_THIS = "Use this one"

    def __init__(self, draft: Draft, found: bool) -> None:
        super().__init__()
        self.draft = draft
        self.found = found

    def body(self) -> ComposeResult:
        yield header("New sandbox — Provide config", "2/3")
        if self.found:
            yield Static(f"Found {self.draft.default_config}", markup=False)
            choices = [self.USE_THIS, "Choose a different path"]
        else:
            yield Static(f"No {CONFIG_DIR}/{CONFIG_FILE} in {self.draft.folder}", markup=False)
            choices = [self.INITIALIZE, "Use a config from another path"]
        yield OptionList(*choices, id="choices")
        yield Static("Enter to choose  Esc to go back", classes="hint")

    def on_mount(self) -> None:
        self.query_one("#choices").focus()

    def on_option_list_option_selected(self, event: OptionList.OptionSelected) -> None:
        event.stop()
        choice = str(event.option.prompt)
        if choice == self.USE_THIS:
            self.app.push_screen(NameStep(replace(self.draft, config=self.draft.default_config)))
        elif choice == self.INITIALIZE:
            self.app.push_screen(NameStep(
                replace(self.draft, config=self.draft.default_config, initialize=True)
            ))
        else:
            self.app.push_screen(ConfigPathStep(self.draft))


class ConfigPathStep(WizardStep):
    """2/3 — a config file somewhere else."""

    def __init__(self, draft: Draft) -> None:
        super().__init__()
        self.draft = draft

    def body(self) -> ComposeResult:
        yield header("New sandbox — Provide config", "2/3")
        yield self.field("Config", "", "config")
        yield Static("", id="warning", classes="warning line", markup=False)
        yield Static("Enter to continue  Esc to go back", classes="hint")

    def on_mount(self) -> None:
        self.query_one("#config").focus()

    def on_input_changed(self, event: Input.Changed) -> None:
        self.query_one("#warning", Static).update("")

    def on_input_submitted(self, event: Input.Submitted) -> None:
        event.stop()
        if not event.value.strip():
            return
        config = self.resolve(event.value)
        if not config.is_file():
            self.query_one("#warning", Static).update(f"! Config not found: {config}")
            return
        self.app.push_screen(NameStep(replace(self.draft, config=config)))


class NameStep(WizardStep):
    """3/3 — the name; Enter registers."""

    def __init__(self, draft: Draft) -> None:
        super().__init__()
        self.draft = draft

    def body(self) -> ComposeResult:
        yield header("New sandbox — Name", "3/3")
        yield self.field("Name", self.draft.folder.name, "name")
        yield Static("", id="warning", classes="warning line", markup=False)
        yield Static(f"Folder  {self.draft.folder}", classes="line", markup=False)
        yield Static(f"Config  {self.draft.config}", markup=False)
        yield Static("Enter to register (asks for admin)  Esc to go back", classes="hint")

    def on_mount(self) -> None:
        self.query_one("#name").focus()

    def on_input_changed(self, event: Input.Changed) -> None:
        self.query_one("#warning", Static).update("")

    def on_input_submitted(self, event: Input.Submitted) -> None:
        event.stop()
        name = event.value.strip()
        if not name:
            return
        problem = self.app.engine.name_problem(name)
        if problem is not None:
            self.query_one("#warning", Static).update(f"! {problem}")
            return
        # Case-insensitive, like the account names behind sandboxes.
        if any(r.name.lower() == name.lower() for r in self.app.engine.list()):
            self.query_one("#warning", Static).update(
                f"! A sandbox named {name} already exists"
            )
            return
        self.register(name)

    @work(exclusive=True, group="engine")
    async def register(self, name: str) -> None:
        """Initialize writes the config only now, and takes it back if
        register doesn't go through — nothing is left behind."""
        app, draft = self.app, self.draft
        created_dir = False
        if draft.initialize:
            created_dir = not (draft.folder / CONFIG_DIR).exists()
            try:
                app.engine.init(draft.folder)
            except Exception as e:
                from sbx.tui.dialogs import MessageDialog
                await app.push_screen_wait(MessageDialog(str(e)))
                return
        config = None if draft.config == draft.default_config else draft.config

        def register():
            try:
                return app.engine.register(draft.folder, config, name)
            except BaseException:
                if draft.initialize:
                    _take_back(draft, created_dir)
                raise

        if not await app.attempt(register):
            return
        app.go_home(select=name)


def _take_back(draft: Draft, created_dir: bool) -> None:
    """Remove the config Initialize wrote (and its folder, if it made it)."""
    if created_dir:
        shutil.rmtree(draft.folder / CONFIG_DIR, ignore_errors=True)
    else:
        draft.default_config.unlink(missing_ok=True)
