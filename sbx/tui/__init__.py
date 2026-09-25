"""Fullscreen terminal UI — the screens in the TUI spec, on top of the engine."""
from __future__ import annotations


def run_tui(engine) -> None:
    from sbx.tui.app import SbxApp

    SbxApp(engine).run()
