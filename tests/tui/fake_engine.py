"""An in-memory engine for TUI tests: records every call, no UAC, no
sandboxes. Script it with `fail`, `repair`, `mounts_differ`, `hold`."""
from __future__ import annotations

import threading
from dataclasses import replace
from datetime import datetime
from pathlib import Path

from sbx.config import scaffold_config
from sbx.engine import PreparedStart
from sbx.store import SandboxRecord, SandboxState, Session


def record(name: str, project: Path, state: str = "registered", sessions: int = 0,
           config: Path | None = None) -> SandboxRecord:
    project = Path(project)
    return SandboxRecord(
        project_path=project,
        name=name,
        state=SandboxState(state),
        account=f"sbx-{name}",
        profile_path=Path(f"C:/Users/sbx-{name}"),
        config_path=config or project / ".sandbox" / "config.json",
        sessions=[Session(f"s{i}", 1000 + i, f"job-{i}") for i in range(sessions)],
        created_at=datetime(2026, 9, 26),
    )


class FakeEngine:
    def __init__(self, installed: bool = True, records: list[SandboxRecord] = (),
                 missing_shells: tuple[str, ...] = ()) -> None:
        self.installed = installed
        self.records = list(records)
        self.missing_shells = set(missing_shells)
        self.on_elevate = None
        self.calls: list[tuple] = []
        self.fail: dict[str, Exception] = {}   # method name → raised on every call
        self.install_warnings: list[str] = []
        self.repair = False                    # prepare_start repairs mounts (elevates)
        self.mounts_differ = False
        self.hold = threading.Event()          # clear it to park engine calls
        self.hold.set()

    def _call(self, name: str, *args, elevate: str | None = None) -> None:
        self.calls.append((name, *args))
        if elevate is not None and self.on_elevate is not None:
            self.on_elevate(elevate)
        self.hold.wait()
        if name in self.fail:
            raise self.fail[name]

    def called(self, name: str) -> list[tuple]:
        return [c[1:] for c in self.calls if c[0] == name]

    def get(self, name: str) -> SandboxRecord | None:
        return next((r for r in self.records if r.name == name), None)

    # ── the engine surface the TUI uses ───────────────────────

    def is_installed(self) -> bool:
        return self.installed

    def name_problem(self, name: str) -> str | None:
        from sbx.engine import Engine
        return Engine.name_problem(self, name)

    def shell_found(self, kind) -> bool:
        return kind.value not in self.missing_shells

    def install(self) -> dict:
        self._call("install", elevate="install")
        self.installed = True
        return {"warnings": list(self.install_warnings)}

    def uninstall(self) -> None:
        self._call("uninstall", elevate="uninstall_cleanup")
        self.records.clear()
        self.installed = False

    def init(self, project_path) -> Path:
        self._call("init", Path(project_path))
        return scaffold_config(Path(project_path))

    def register(self, project_path, config_path=None, name=None) -> SandboxRecord:
        self._call("register", Path(project_path), config_path, name, elevate="create_mounts")
        r = record(name, Path(project_path),
                   config=Path(config_path) if config_path else None)
        self.records.append(r)
        return r

    def unregister(self, sandbox: str) -> None:
        self._call("unregister", sandbox, elevate="destroy_mounts")
        self.records.remove(self.get(sandbox))

    def stop(self, sandbox: str) -> None:
        self._call("stop", sandbox)
        self.set_state(sandbox, "stopped")

    def list(self) -> list[SandboxRecord]:
        return list(self.records)

    def prepare_start(self, sandbox: str) -> PreparedStart:
        self._call("prepare_start", sandbox,
                   elevate="repair_mounts" if self.repair else None)
        r = self.get(sandbox)
        attaching = r.state == SandboxState.running
        return PreparedStart(r, attaching, attaching and self.mounts_differ, None, "cmd.exe")

    def session_ended(self, sandbox: str, session: str) -> None:
        self._call("session_ended", sandbox, session)

    # ── test helpers ──────────────────────────────────────────

    def set_state(self, name: str, state: str, sessions: int = 0) -> None:
        i = self.records.index(self.get(name))
        self.records[i] = replace(
            self.records[i], state=SandboxState(state),
            sessions=[Session(f"s{n}", 1000 + n, f"job-{n}") for n in range(sessions)],
        )
