from __future__ import annotations

from textual.widgets import Static

LOGO = """\
      █
▗█▀▀  █▛▀▙▖ ▝▚▄  ▄▛
 ▀▀█▖ █▌ █▌  ▗▟▀▜▄   ▖
▝▀▀▀  ▀▀▀▘ ▝▀▘   ▝▀▀▀"""


class Logo(Static):
    """The sbx logo, on top of every screen."""

    DEFAULT_CSS = """
    Logo {
        height: 4;
        margin: 1 0 0 2;
        color: $accent;
    }
    """

    def __init__(self) -> None:
        super().__init__(LOGO, markup=False)
