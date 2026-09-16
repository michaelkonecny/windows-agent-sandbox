from __future__ import annotations

import logging
import shutil
from dataclasses import replace
from datetime import datetime
from pathlib import Path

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
from sbx.elevation import run_elevated
from sbx.errors import SandboxError
from sbx.identity import (
    account_exists,
    leftover_sandbox_names,
    sandbox_name,
    suffixed_name,
)
from sbx.mounts import MountSpec
from sbx.process import (
    SHELL_EXECUTABLES,
    StartHandle,
    resolve_shell,
    sandbox_is_running,
    sandbox_job_name,
)
from sbx.store import SandboxRecord, SandboxState, Store

log = logging.getLogger(__name__)

# How far the collision suggestion will count before giving up and telling
# the user to pick a name themselves.
MAX_SUFFIX = 99


class NameCollision(SandboxError):
    """The requested name is already in use by another project.

    Carries what the CLI needs to prompt: the name that clashed, the
    project holding it, and the next free suffixed name to offer.
    """

    def __init__(self, name: str, used_by: Path, suggestion: str) -> None:
        super().__init__(
            f"sandbox name {name!r} is already used by {used_by}"
        )
        self.name = name
        self.used_by = used_by
        self.suggestion = suggestion


class Engine:
    def __init__(self, store: Store | None = None) -> None:
        self.store = store or Store()
        self._handles: dict[str, StartHandle] = {}

    def install(self, proxy_port: int | None = None) -> dict:
        from sbx.network import (
            port_is_free,
            proxy_port as configured_proxy_port,
            set_proxy_port,
        )

        if proxy_port is not None:
            set_proxy_port(proxy_port)
        port = configured_proxy_port()

        # Checked before it goes into a firewall rule, and refused rather
        # than worked around: silently choosing another port would leave
        # every sandbox blocked with the rule still reading correctly.
        if not port_is_free(port):
            raise SandboxError(
                f"proxy port {port} is already in use; free it or choose "
                f"another with --proxy-port"
            )

        run_elevated("install_infrastructure", {"proxy_port": port})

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
        return {"warnings": warnings, "proxy_port": port}

    def init(self, project_path: str | Path) -> Path:
        return scaffold_config(Path(project_path))

    def create(
        self,
        config_path: str | Path,
        name: str | None = None,
    ) -> SandboxRecord:
        config_path = Path(config_path).resolve()
        if not config_path.exists():
            raise SandboxError(f"config not found: {config_path}")

        cfg = load_config(config_path)
        project_path = config_path.parent.parent

        name = sandbox_name(project_path, name)
        existing = self.store.get_by_name(name)
        if existing is not None:
            # Refused rather than resolved here: the name becomes an
            # account, a profile and a set of ACLs, so one is never
            # allocated that the user did not choose.  The CLI turns this
            # into an editable prompt.
            raise NameCollision(
                name, existing.project_path,
                self.suggest_name(project_path, name),
            )

        if account_exists(name):
            # A leftover from a destroy that died midway. Removed rather
            # than reused, so it cannot carry old group membership or ACLs
            # into the new sandbox — and its mounts go first, because
            # deleting the profile would otherwise follow a still-mapped
            # bind link into the backing files.
            log.warning(
                "a sandbox named %s was left behind by an earlier destroy; "
                "removing it before creating this one", name,
            )
            self._remove_sandbox(name)

        account = run_elevated("create_account", {"name": name})["account"]

        specs = [
            MountSpec(source=m.source, target=m.target, account=account)
            for m in cfg.mounts
        ]
        try:
            run_elevated("create_mounts", {
                "sandbox_name": name,
                "specs": [
                    {"source": str(s.source), "target": s.target,
                     "account": s.account}
                    for s in specs
                ],
            })
        except Exception:
            # Nothing half-built is left behind: the account exists but has
            # no usable sandbox around it, and the next create would find
            # it and have to reclaim it.
            run_elevated("delete_account", {"name": name})
            raise

        record = SandboxRecord(
            project_path=project_path,
            name=name,
            state=SandboxState.created,
            account=account,
            config_path=config_path,
            pids=[],
            job_handle=None,
            created_at=datetime.now(),
        )
        self.store.add(record)
        log.info("created sandbox %s as %s", name, account)
        return record

    def suggest_name(self, project_path: Path, base: str) -> str:
        """The first suffixed name no sandbox is using.

        Offered when a name collides, so it has to survive the same
        validation as anything the user could type instead.
        """
        taken = {record.name.lower() for record in self.store.list()}
        for n in range(2, MAX_SUFFIX + 1):
            candidate = suffixed_name(base, n)
            if candidate.lower() not in taken:
                return sandbox_name(project_path, candidate)
        raise SandboxError(
            f"every name from {suffixed_name(base, 2)} to "
            f"{suffixed_name(base, MAX_SUFFIX)} is taken; pass --name"
        )

    def start(
        self, project_path: str | Path,
        cols: int | None = None, rows: int | None = None,
    ) -> StartHandle:
        from sbx.network import register_sandbox
        from sbx.process import sandbox_is_running, start_sandbox

        project_path = Path(project_path).resolve()
        record = self.store.get(project_path)
        if record is None:
            raise SandboxError(f"no sandbox for {project_path}")

        # Starting twice otherwise fails silently: the second runner
        # connects to the first host's named pipes and the second host
        # waits for a connection that never comes.
        if sandbox_is_running(record.name):
            raise SandboxError(
                f"sandbox {record.name} is already running; "
                f"stop it before starting it again"
            )

        cfg = load_config(record.config_path)
        shell_path = resolve_shell(cfg.shell)

        proxy_port = None
        if cfg.network != NetworkPreset.none:
            from sbx.network import ensure_proxy_running
            ctl = ensure_proxy_running()
            from sbx.proxy import read_pid_file
            info = read_pid_file()
            if info:
                proxy_port = info.get("proxy_port")

        handle = start_sandbox(
            sandbox_name=record.name,
            shell=shell_path,
            network_preset=cfg.network,
            proxy_port=proxy_port,
            cols=cols,
            rows=rows,
        )

        if cfg.network != NetworkPreset.none:
            register_sandbox(handle.job_name, cfg.network)

        self.store.update(
            project_path,
            state=SandboxState.running,
            pids=[handle.runner_pid],
        )
        self._handles[record.name] = handle
        log.info("started sandbox %s", record.name)
        return handle

    def stop(self, project_path: str | Path) -> None:
        from sbx.network import deregister_sandbox
        from sbx.process import stop_sandbox

        project_path = Path(project_path).resolve()
        record = self.store.get(project_path)
        if record is None:
            raise SandboxError(f"no sandbox for {project_path}")

        if record.name in self._handles:
            self._handles[record.name].close()
            del self._handles[record.name]

        try:
            # The Job Object name, which is the key start registered the
            # policy under. Passing the sandbox name left the policy in
            # the proxy forever, and because the job name repeats for a
            # sandbox of the same name, a later one could inherit it.
            deregister_sandbox(sandbox_job_name(record.name))
        except Exception:
            pass

        try:
            stop_sandbox(record.name)
        except Exception as e:
            log.warning("stop_sandbox failed: %s", e)

        self.store.update(
            project_path,
            state=SandboxState.stopped,
            pids=[],
        )
        log.info("stopped sandbox %s", record.name)

    def destroy(self, project_path: str | Path) -> None:
        project_path = Path(project_path).resolve()
        record = self.store.get(project_path)
        if record is None:
            raise SandboxError(f"no sandbox for {project_path}")

        # The live state, not the stored one: a sandbox the user exited is
        # still recorded as running, and stopping it again just logs a
        # failure to open a Job Object that is already gone.
        if self._live_state(record) == SandboxState.running:
            self.stop(project_path)

        # Mounts first: their ACEs name the account, and the bind links
        # live in the profile the account deletion takes away.
        self._remove_sandbox(record.name)
        self.store.remove(project_path)
        log.info("destroyed sandbox %s", record.name)

    def uninstall(self) -> None:
        for record in self.store.list():
            try:
                self.destroy(record.project_path)
            except Exception as e:
                log.warning("failed to destroy %s: %s", record.name, e)

        # Whatever a failed destroy left behind, which no store record
        # points at any more.
        for name in leftover_sandbox_names():
            log.warning("sweeping leftover sandbox %s", name)
            try:
                self._remove_sandbox(name)
            except Exception as e:
                log.warning("could not sweep %s: %s", name, e)

        result = run_elevated("uninstall_cleanup")
        for leftover in result.get("swept", []):
            log.warning("swept leftover profile %s", leftover)
        log.info("uninstalled sbx")

    def _remove_sandbox(self, name: str) -> None:
        """Take a sandbox's mounts away, then its account and profile.

        Always in that order. DeleteProfileW deletes the profile directory
        recursively, so a bind link still mapped inside it would send that
        delete straight into the backing files.
        """
        run_elevated("destroy_mounts", {"sandbox_name": name})
        run_elevated("delete_account", {"name": name})

    def _live_state(self, record: SandboxRecord) -> SandboxState:
        """What the sandbox's state actually is.

        The store holds what the engine last did, and a sandbox can end
        without telling it — the user types `exit`, or the shell dies — so
        a stored "running" outlives the sandbox. The Job Object exists
        exactly while the runner does, which makes it the truth. Only
        "running" can go stale this way; "created" and "stopped" cannot.
        """
        if record.state == SandboxState.running and not sandbox_is_running(
            record.name
        ):
            return SandboxState.stopped
        return record.state

    def list(self) -> list[SandboxRecord]:
        return [
            replace(record, state=self._live_state(record))
            for record in self.store.list()
        ]

    def status(self, project_path: str | Path) -> dict:
        project_path = Path(project_path).resolve()
        record = self.store.get(project_path)
        if record is None:
            raise SandboxError(f"no sandbox for {project_path}")

        state = self._live_state(record)
        result = {
            "name": record.name,
            "state": state.value,
            "account": record.account,
            "project_path": str(record.project_path),
            "config_path": str(record.config_path),
            "created_at": record.created_at.isoformat(),
        }
        if state == SandboxState.running:
            # Stale PIDs are worse than none: they may name some unrelated
            # process that has since reused the number.
            result["pids"] = record.pids
        return result
