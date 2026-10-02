"""Keys as the bytes a VT terminal sends — for keys typed during a start,
which go to the shell once it runs (as `sbx start` would let them)."""
from __future__ import annotations

from textual.events import Key

# Keys whose bytes aren't their character (or that have none).
SEQUENCES = {
    "enter": "\r",
    "tab": "\t",
    "backspace": "\x7f",
    "escape": "\x1b",
    "up": "\x1b[A",
    "down": "\x1b[B",
    "right": "\x1b[C",
    "left": "\x1b[D",
    "home": "\x1b[H",
    "end": "\x1b[F",
    "insert": "\x1b[2~",
    "delete": "\x1b[3~",
    "pageup": "\x1b[5~",
    "pagedown": "\x1b[6~",
    "f1": "\x1bOP",
    "f2": "\x1bOQ",
    "f3": "\x1bOR",
    "f4": "\x1bOS",
    "f5": "\x1b[15~",
    "f6": "\x1b[17~",
    "f7": "\x1b[18~",
    "f8": "\x1b[19~",
    "f9": "\x1b[20~",
    "f10": "\x1b[21~",
    "f11": "\x1b[23~",
    "f12": "\x1b[24~",
}


def key_bytes(event: Key) -> bytes:
    """The key's bytes; b"" for a key with no terminal encoding."""
    if event.key in SEQUENCES:
        return SEQUENCES[event.key].encode()
    if event.key.startswith("ctrl+") and len(event.key) == 6 and event.key[5].isalpha():
        return bytes([ord(event.key[5].lower()) - ord("a") + 1])
    if event.character and (event.character.isprintable() or len(event.key) == 1):
        return event.character.encode("utf-8")
    return b""
