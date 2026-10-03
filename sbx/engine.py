from __future__ import annotations

import logging
import shutil
from dataclasses import dataclass
from datetime import datetime
from pathlib import Path
from typing import Callable

from sbx.config import (
    CONFIG_DIR,
    CONFIG_FILE,
    Mount,
    NetworkPreset,
    SandboxConfig,
    ShellKind,
    load_config,
    scaffold_config,
)
from sbx import mounts, winapi
from sbx.elevation import run_elevated
from sbx.errors import ProcessError, SandboxError
from sbx.identity import NAME_HINT, check_sandbox_name, is_installed
from sbx.mounts import MountSpec
from sbx.process import SHELL_EXECUTABLES, StartHandle, resolve_shell
from sbx.store import SandboxRecord, SandboxState, Session, Store

log = logging.getLogger(__name__)


@dataclass(frozen=True)
class PreparedStart:
    """A sandbox checked (and reconciled) for a new session; nothing launched.
    mounts_differ is only meaningful when attaching."""
    record: SandboxRecord
    attaching: bool
    mounts_differ: bool
    config: SandboxConfig
    shell_path: str


class Engine:
    def __init__(
        self,
        store: Store | None = None,
        on_elevate: Callable[[str], None] | None = None,
    ) -> None:
        """on_elevate: called with the operation name right before each UAC
        prompt — a UI shows its waiting overlay from it."""
        self.store = store or Store()
        self.on_elevate = on_elevate
        self._handles: dict[str, StartHandle] = {}  # by session id

    def _elevate(self, operation: str, args: dict | None = None) -> dict:
        if self.on_elevate is not None:
            self.on_elevate(operation)
        return run_elevated(operation, args)

    def is_installed(self) -> bool:
        return is_installed()

    def shell_found(self, kind: ShellKind) -> bool:
        try:
            resolve_shell(kind)
        except ProcessError:
            return False
        return True

    def install(self) -> dict:
        self._elevate("install")
        warnings = []
        for kind in ShellKind:
            path = SHELL_EXECUTABLES.get(kind)
            if path and not Path(path).is_file():
                found = shutil.which(path)
                if not found:
                    warnings.append(f"shell not found: {kind.value} ({path})")
        if warnings:
            for w in warnings:
                log.warning(w)
        return {"warnings": warnings}

    def init(self, project_path: str | Path) -> Path:
        return scaffold_config(Path(project_path))

    def register(
        self,
        project_path: str | Path = ".",
        config_path: str | Path | None = None,
        name: str | None = None,
    ) -> SandboxRecord:
        """Set up the sandbox for a project folder. The config defaults to
        <project>/.sandbox/config.json; `.` in its mounts is the folder."""
        project_path = Path(project_path).resolve()
        if project_path.is_file():
            raise SandboxError(
                f"{project_path} is a file — pass the project folder, "
                f"or the config file with --config"
            )
        if not project_path.is_dir():
            raise SandboxError(f"project folder not found: {project_path}")
        config_path = Path(
            config_path or project_path / CONFIG_DIR / CONFIG_FILE
        ).resolve()
        if not config_path.exists():
            raise SandboxError(f"config not found: {config_path}")

        cfg = load_config(config_path, project_root=project_path)

        if name is None:
            name = project_path.name
        check_sandbox_name(name)

        existing = self.store.get_by_name(name)   # case-insensitive, like account names
        if existing is not None:
            raise SandboxError(f"sandbox name '{name}' already exists")

        # One elevation: the account, its profile and the mounts, all or nothing.
        result = self._elevate("register_sandbox", {
            "sandbox_name": name,
            "specs": [{"source": str(m.source), "target": m.target} for m in cfg.mounts],
        })

        record = SandboxRecord(
            project_path=project_path,
            name=name,
            state=SandboxState.registered,
            account=result["account"],
            profile_path=Path(result["profile_path"]),
            config_path=config_path,
            sessions=[],
            created_at=datetime.now(),
        )
        self.store.add(record)
        log.info("registered sandbox %s (account %s)", name, record.account)
        return record

    def name_problem(self, name: str) -> str | None:
        """Why `name` can't be a sandbox name (the rule, without the CLI's
        --name hint), or None. Pure — for UIs."""
        try:
            check_sandbox_name(name)
        except SandboxError as e:
            return str(e).replace(NAME_HINT, "")
        return None

    def prepare_start(self, sandbox: str | Path) -> PreparedStart:
        """Checks for a new session. A sandbox that isn't running is brought
        up to date (see spec, Start reconciliation) — the only step that may
        elevate. Raises on refusal. Launches nothing; never registers."""
        try:
            record = self._resolve(sandbox)
        except SandboxError as e:
            raise SandboxError(f"{e} — register one with: sbx register")
        if not is_installed():
            raise SandboxError("sbx is not installed — run: sbx install")
        if record.legacy:
            raise SandboxError(
                f"sandbox {record.name} was registered by an older sbx — "
                f"unregister it and register it again")
        record = self._prune(record)

        cfg = load_config(record.config_path, project_root=record.project_path)
        shell_path = resolve_shell(cfg.shell)
        account_sid = winapi.account_sid(record.account)
        specs = [
            MountSpec(source=m.source, target=m.target, account_sid=account_sid)
            for m in cfg.mounts
        ]
        attaching = record.state == SandboxState.running
        differ = False
        if attaching:
            # Changing mounts under a live session would pull files out from under it.
            differ = mounts.differs(record.name, specs)
            if differ:
                log.warning(
                    "config mounts changed — they apply once all sessions of %s end",
                    record.name,
                )
        else:
            fix = mounts.inspect(record.name, specs, workspace_root=record.profile_path)
            if not fix.empty():
                self._elevate("repair_mounts", {
                    "sandbox_name": record.name, "repair": fix.to_dict(),
                    "workspace_root": str(record.profile_path),
                })
        return PreparedStart(record, attaching, differ, cfg, shell_path)

    def run_session(
        self, prepared: PreparedStart, size: tuple[int, int] | None = None,
    ) -> StartHandle:
        """Open a new session in the prepared sandbox.
        size: the host terminal's (cols, rows); None for the default."""
        from sbx import process
        from sbx.network import register_sandbox

        from sbx.network import ensure_proxy_running
        from sbx.proxy import read_pid_file

        record, cfg = prepared.record, prepared.config
        # Every session registers, none included: the proxy lets callers in no
        # sandbox's job reach the CA hosts (Schannel's revocation runs in
        # lsass), so a sandbox's own processes must always be known.
        ensure_proxy_running()
        info = read_pid_file()
        proxy_port = info.get("proxy_port") if info else None

        handle = process.start_sandbox(
            sandbox_name=record.name,
            account=record.account,
            shell=prepared.shell_path,
            network_preset=cfg.network,
            proxy_port=proxy_port,
            **({"size": size} if size else {}),
        )

        register_sandbox(handle.job_name, cfg.network)

        self.store.add_session(
            record.project_path,
            Session(id=handle.session, runner_pid=handle.runner_pid, job_name=handle.job_name),
        )
        self._handles[handle.session] = handle
        log.info("started sandbox %s, session %s", record.name, handle.session)
        return handle

    def _prune(self, record: SandboxRecord) -> SandboxRecord:
        """Drop sessions whose runner is gone (host CLI killed, reboot)."""
        from sbx.network import deregister_sandbox

        for session in record.sessions:
            if not winapi.process_alive(session.runner_pid):
                deregister_sandbox(session.job_name)
                self.store.remove_session(record.project_path, session.id)
        record = self.store.get(record.project_path)
        if record.state == SandboxState.running and not record.sessions:
            self.store.update(record.project_path, state=SandboxState.stopped)
            record = self.store.get(record.project_path)
        return record

    def stop(self, sandbox: str | Path) -> None:
        """Terminate every session of the sandbox."""
        from sbx import process
        from sbx.network import deregister_sandbox

        record = self._resolve(sandbox)
        for session in record.sessions:
            handle = self._handles.pop(session.id, None)
            if handle is not None:
                handle.close()
            try:
                deregister_sandbox(session.job_name)
            except Exception:
                pass
            try:
                process.stop_job(session.job_name)
            except Exception as e:
                log.warning("stop_job failed: %s", e)

        self.store.update(record.project_path, state=SandboxState.stopped, sessions=[])
        log.info("stopped sandbox %s", record.name)

    def session_ended(self, sandbox: str | Path, session: str) -> None:
        """Record that one session's shell has exited."""
        from sbx.network import deregister_sandbox

        try:
            record = self._resolve(sandbox)
        except SandboxError:
            return
        ended = next((s for s in record.sessions if s.id == session), None)
        if ended is None:
            return
        self._handles.pop(session, None)
        try:
            deregister_sandbox(ended.job_name)
        except Exception as e:
            log.warning("deregister failed: %s", e)
        self.store.remove_session(record.project_path, session)

    def unregister(self, sandbox: str | Path) -> None:
        record = self._resolve(sandbox)
        project_path = record.project_path

        if record.state == SandboxState.running:
            self.stop(record.name)

        # Mounts, then the account with its profile and credentials. A legacy
        # (shared-account) record has mounts only.
        self._elevate("unregister_sandbox", {
            "sandbox_name": record.name, "account": record.account,
            "workspace_root": str(record.profile_path),
        })
        self.store.remove(project_path)
        log.info("unregistered sandbox %s", record.name)

    def uninstall(self) -> None:
        for record in self.store.list():
            try:
                self.unregister(record.project_path)
            except Exception as e:
                log.warning("failed to unregister %s: %s", record.name, e)

        from sbx.network import stop_proxy
        stop_proxy()
        self._elevate("uninstall_cleanup")
        log.info("uninstalled sbx")

    def _resolve(self, sandbox: str | Path) -> SandboxRecord:
        """Find a sandbox by name, project path, or the project's config path."""
        record = self.store.get_by_name(str(sandbox))
        if record is not None:
            return record
        path = Path(sandbox).resolve()
        candidates = [path]
        if path.parent.name == CONFIG_DIR:
            candidates.append(path.parent.parent)
        for candidate in candidates:
            record = self.store.get(candidate)
            if record is not None:
                return record
        raise SandboxError(f"no sandbox named or at {sandbox}")

    def list(self) -> list[SandboxRecord]:
        return self.store.list()

    def status(self, sandbox: str | Path) -> dict:
        record = self._resolve(sandbox)
        project_path = record.project_path

        result = {
            "name": record.name,
            "state": record.state.value,
            "account": record.account,
            "project_path": str(record.project_path),
            "config_path": str(record.config_path),
            "created_at": record.created_at.isoformat(),
        }
        if record.sessions:
            from sbx import process
            result["sessions"] = {
                s.id: [s.runner_pid] + [
                    p for p in process.session_pids(s.job_name) if p != s.runner_pid
                ]
                for s in record.sessions
            }
        return result
