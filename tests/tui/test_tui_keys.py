"""F40: keys the TUI collects during a start, as the bytes a terminal sends."""
from __future__ import annotations

import pytest
from textual.events import Key

from sbx.tui.keys import key_bytes


@pytest.mark.parametrize("key, character, expected", [
    ("a", "a", b"a"),
    ("A", "A", b"A"),
    ("space", " ", b" "),
    ("exclamation_mark", "!", b"!"),
    ("ü", "ü", "ü".encode()),
    ("enter", "\r", b"\r"),
    ("tab", "\t", b"\t"),
    ("backspace", "\x08", b"\x7f"),
    ("escape", "\x1b", b"\x1b"),
    ("up", None, b"\x1b[A"),
    ("down", None, b"\x1b[B"),
    ("right", None, b"\x1b[C"),
    ("left", None, b"\x1b[D"),
    ("home", None, b"\x1b[H"),
    ("end", None, b"\x1b[F"),
    ("insert", None, b"\x1b[2~"),
    ("delete", None, b"\x1b[3~"),
    ("pageup", None, b"\x1b[5~"),
    ("pagedown", None, b"\x1b[6~"),
    ("f1", None, b"\x1bOP"),
    ("f5", None, b"\x1b[15~"),
    ("f12", None, b"\x1b[24~"),
    ("ctrl+a", None, b"\x01"),
    ("ctrl+z", "\x1a", b"\x1a"),
])
def test_f40_key_bytes(key, character, expected):
    assert key_bytes(Key(key, character)) == expected


def test_f40_unknown_key_is_dropped():
    assert key_bytes(Key("ctrl+shift+f13", None)) == b""
