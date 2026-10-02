from __future__ import annotations

import json
from contextlib import contextmanager
from pathlib import Path

import pytest

from fake_engine import FakeEngine, record
from sbx.tui.app import SbxApp

SIZE = (80, 24)


class Attach:
    """Stands in for cli.attach_session: records the hand-over, returns
    a scripted exit code."""

    def __init__(self) -> None:
        self.code = 0
        self.prepared = []
        self.type_ahead = []

    def __call__(self, engine, prepared, type_ahead: bytes = b"") -> int:
        self.prepared.append(prepared)
        self.type_ahead.append(type_ahead)
        return self.code


def make_app(engine: FakeEngine, cwd: Path, attach: Attach | None = None) -> SbxApp:
    app = SbxApp(engine, cwd=cwd, attach=attach or Attach())

    @contextmanager
    def suspend():
        # The headless test driver can't suspend; record that it was entered.
        app.suspended = getattr(app, "suspended", 0) + 1
        yield

    app.suspend = suspend

    exit = app.exit
    app.exited = False

    def record_exit(*args, **kwargs):
        app.exited = True
        exit(*args, **kwargs)

    app.exit = record_exit
    return app


def write_config(project: Path, data: dict | None = None, text: str | None = None) -> Path:
    path = project / ".sandbox" / "config.json"
    path.parent.mkdir(parents=True, exist_ok=True)
    if text is None:
        text = json.dumps(data if data is not None else {
            "mounts": [{"source": ".", "target": "repo"}],
            "shell": "git-bash",
            "network": "claude-api-only",
        }, indent=2)
    path.write_text(text, encoding="utf-8")
    return path


@pytest.fixture
def project(tmp_path) -> Path:
    p = tmp_path / "my-project"
    p.mkdir()
    return p.resolve()


@pytest.fixture
def attach() -> Attach:
    return Attach()
