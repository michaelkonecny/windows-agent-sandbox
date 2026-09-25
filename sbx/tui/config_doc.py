from __future__ import annotations

import copy
import json
from pathlib import Path

# The config's own defaults for absent keys (see config.load_config).
DEFAULT_SHELL = "git-bash"
DEFAULT_NETWORK = "none"


class ConfigInvalid(Exception):
    """The file isn't a config the TUI can show; the message says why."""


class ConfigDoc:
    """A config file as the settings screen edits it: the raw JSON, so
    saving keeps keys the TUI doesn't know and mount sources as written."""

    def __init__(self, data: dict) -> None:
        self.data = data
        self._saved = copy.deepcopy(data)

    @classmethod
    def load(cls, path: Path) -> ConfigDoc:
        """Raises FileNotFoundError, or ConfigInvalid with the parse error."""
        raw = Path(path).read_text(encoding="utf-8")
        try:
            data = json.loads(raw)
        except json.JSONDecodeError as e:
            raise ConfigInvalid(f"{e.msg} (line {e.lineno}, column {e.colno})")
        if not isinstance(data, dict):
            raise ConfigInvalid("top level must be an object")
        mounts = data.get("mounts", [])
        if not isinstance(mounts, list) or not all(isinstance(m, dict) for m in mounts):
            raise ConfigInvalid("mounts must be a list of objects")
        return cls(data)

    @property
    def modified(self) -> bool:
        return self.data != self._saved

    @property
    def shell(self) -> str:
        return self.data.get("shell", DEFAULT_SHELL)

    @shell.setter
    def shell(self, value: str) -> None:
        self.data["shell"] = value

    @property
    def network(self) -> str:
        return self.data.get("network", DEFAULT_NETWORK)

    @network.setter
    def network(self, value: str) -> None:
        self.data["network"] = value

    @property
    def mounts(self) -> list[dict]:
        return self.data.get("mounts", [])

    def add_mount(self, source: str, target: str) -> None:
        self.data.setdefault("mounts", []).append({"source": source, "target": target})

    def remove_mount(self, index: int) -> None:
        del self.data["mounts"][index]

    def save(self, path: Path) -> None:
        Path(path).write_text(json.dumps(self.data, indent=2) + "\n", encoding="utf-8")
        self._saved = copy.deepcopy(self.data)
