from __future__ import annotations

import json
import logging
import os
import re
from dataclasses import dataclass, field
from pathlib import Path

from sbx import winapi
from sbx.errors import MountError

log = logging.getLogger(__name__)

@dataclass
class MountSpec:
    source: Path
    target: str
    account_sid: str           # the sandbox account granted on source


def _spec_to_dict(s: MountSpec) -> dict:
    return {"source": str(s.source), "target": s.target, "account_sid": s.account_sid}


def _spec_from_dict(d: dict) -> MountSpec:
    # Metadata from the shared-account model names a synthetic SID instead.
    sid = d.get("account_sid") or d["sandbox_sid"]
    return MountSpec(source=Path(d["source"]), target=d["target"], account_sid=sid)


@dataclass
class MountRepair:
    """What start reconciliation must fix — found unprivileged by `inspect`,
    applied elevated by `repair`."""
    add: list[MountSpec] = field(default_factory=list)       # in config, not in metadata
    remove: list[MountSpec] = field(default_factory=list)    # in metadata, not in config
    regrant: list[MountSpec] = field(default_factory=list)   # source missing an ACE
    relink: list[MountSpec] = field(default_factory=list)    # bind link not live

    def empty(self) -> bool:
        return not (self.add or self.remove or self.regrant or self.relink)

    def to_dict(self) -> dict:
        return {k: [_spec_to_dict(s) for s in v] for k, v in vars(self).items()}

    @classmethod
    def from_dict(cls, d: dict) -> MountRepair:
        return cls(**{k: [_spec_from_dict(s) for s in v] for k, v in d.items()})


def _workspace(sandbox_name: str, workspace_root: Path) -> Path:
    """Bind links live in the <name> folder under workspace_root — the
    sandbox account's profile."""
    return Path(workspace_root) / sandbox_name


def _meta_dir(meta_root: Path | None = None) -> Path:
    return meta_root or (
        Path(os.environ.get("LOCALAPPDATA", "")) / "sbx" / "mounts"
    )


def _meta_path(
    sandbox_name: str, meta_root: Path | None = None
) -> Path:
    return _meta_dir(meta_root) / f"{sandbox_name}.json"


def _save_meta(
    sandbox_name: str,
    specs: list[MountSpec],
    meta_root: Path | None = None,
) -> None:
    meta = _meta_path(sandbox_name, meta_root)
    meta.parent.mkdir(parents=True, exist_ok=True)
    meta.write_text(json.dumps([_spec_to_dict(s) for s in specs]), encoding="utf-8")


def _load_meta(
    sandbox_name: str, meta_root: Path | None = None
) -> list[dict] | None:
    meta = _meta_path(sandbox_name, meta_root)
    if not meta.exists():
        return None
    return json.loads(meta.read_text(encoding="utf-8"))


def _load_specs(sandbox_name: str, meta_root: Path | None = None) -> list[MountSpec]:
    return [_spec_from_dict(e) for e in _load_meta(sandbox_name, meta_root) or []]


def _link(ws: Path, spec: MountSpec) -> None:
    """(Re)create the bind link for one mount; clears a leftover first."""
    target_path = ws / spec.target
    target_path.mkdir(parents=True, exist_ok=True)
    try:
        winapi.remove_bind_link(str(target_path))
    except OSError:
        pass
    try:
        winapi.create_bind_link(str(target_path), str(spec.source))
    except OSError as e:
        raise MountError(
            f"failed to create bind link {target_path} -> {spec.source}: {e}"
        )
    log.info("bind link %s -> %s", target_path, spec.source)


def _grant(spec: MountSpec) -> None:
    try:
        _set_access(str(spec.source), spec.account_sid, grant=True)
    except OSError as e:
        raise MountError(f"failed to set ACL on {spec.source}: {e}")
    log.info("granted %s access to %s", spec.account_sid, spec.source)


def _mount(ws: Path, spec: MountSpec) -> None:
    _link(ws, spec)
    try:
        _grant(spec)
    except MountError:
        winapi.remove_bind_link(str(ws / spec.target))
        raise


def _unmount(ws: Path, spec: MountSpec, revoke: list[str]) -> None:
    """Remove one mount's bind link and placeholder dir; revoke the given SIDs."""
    target_path = ws / spec.target
    try:
        winapi.remove_bind_link(str(target_path))
    except OSError as e:
        log.warning("failed to remove bind link %s: %s", target_path, e)
    else:
        try:
            target_path.rmdir()  # the placeholder; never recursive — see destroy
        except OSError:
            pass
    for sid in revoke:
        try:
            _set_access(str(spec.source), sid, grant=False)
        except OSError as e:
            log.warning("failed to remove ACL from %s: %s", spec.source, e)


def _revocable(spec: MountSpec, still_mounted: list[MountSpec]) -> list[str]:
    """SIDs to revoke from a source this sandbox stops mounting: its account,
    unless another of its own mounts keeps the source. Other sandboxes have
    their own ACEs there."""
    if any(s.source == spec.source for s in still_mounted):
        return []
    return [spec.account_sid]


def create(
    sandbox_name: str,
    specs: list[MountSpec],
    workspace_root: Path,
    meta_root: Path | None = None,
) -> None:
    ws = _workspace(sandbox_name, workspace_root)
    for spec in specs:
        _mount(ws, spec)
    _save_meta(sandbox_name, specs, meta_root)


def destroy(
    sandbox_name: str,
    workspace_root: Path,
    meta_root: Path | None = None,
) -> None:
    ws = _workspace(sandbox_name, workspace_root)
    specs = _load_specs(sandbox_name, meta_root)
    for i, spec in enumerate(specs):
        _unmount(ws, spec, _revocable(spec, specs[i + 1:]))

    if ws.exists():
        try:
            _rmtree(ws)
        except OSError as e:
            log.warning("failed to remove workspace %s: %s", ws, e)

    meta = _meta_path(sandbox_name, meta_root)
    if meta.exists():
        meta.unlink()


def _diff(
    config: list[MountSpec], stored: list[MountSpec],
) -> tuple[list[MountSpec], list[MountSpec], list[MountSpec]]:
    """(add, remove, kept). A changed source under the same target is a
    remove plus an add."""
    by_target = {s.target: s for s in stored}
    add, kept = [], []
    for spec in config:
        old = by_target.get(spec.target)
        (kept if old is not None and old.source == spec.source else add).append(spec)
    kept_targets = {s.target for s in kept}
    remove = [s for s in stored if s.target not in kept_targets]
    return add, remove, kept


def _has_aces(source: Path, sids: list[str]) -> bool:
    """Whether the source's DACL allows every SID. Reading needs no elevation."""
    try:
        sddl = winapi.file_dacl_sddl(str(source))
    except OSError:
        return False
    return all(re.search(rf"\(A;[^;]*;[^;]*;;;{re.escape(sid)}\)", sddl) for sid in sids)


def _link_live(virtual: Path, backing: Path) -> bool:
    """A live bind link resolves to the backing path's file ID; a dead one is
    the placeholder, with its own. Works unprivileged (see spec,
    Assumptions validated)."""
    try:
        v, b = os.stat(virtual), os.stat(backing)
    except OSError:
        return False
    return (v.st_ino, v.st_dev) == (b.st_ino, b.st_dev)


def inspect(
    sandbox_name: str,
    specs: list[MountSpec],
    workspace_root: Path,
    meta_root: Path | None = None,
) -> MountRepair:
    """Diff the config's mounts against stored metadata; check the kept
    mounts' ACEs and bind links. Unprivileged."""
    add, remove, kept = _diff(specs, _load_specs(sandbox_name, meta_root))
    ws = _workspace(sandbox_name, workspace_root)
    return MountRepair(
        add=add,
        remove=remove,
        regrant=[s for s in kept if not _has_aces(s.source, [s.account_sid])],
        relink=[s for s in kept if not _link_live(ws / s.target, s.source)],
    )


def differs(
    sandbox_name: str, specs: list[MountSpec], meta_root: Path | None = None,
) -> bool:
    """Whether the config's mounts differ from the stored ones."""
    add, remove, _ = _diff(specs, _load_specs(sandbox_name, meta_root))
    return bool(add or remove)


def repair(
    sandbox_name: str,
    fix: MountRepair,
    workspace_root: Path,
    meta_root: Path | None = None,
) -> None:
    """Apply a MountRepair and rewrite the metadata. Requires elevation."""
    ws = _workspace(sandbox_name, workspace_root)
    removed = {(s.target, s.source) for s in fix.remove}
    specs = [s for s in _load_specs(sandbox_name, meta_root)
             if (s.target, s.source) not in removed] + fix.add
    # Removals first: a changed mount frees its target for the add.
    for spec in fix.remove:
        _unmount(ws, spec, _revocable(spec, specs))
    for spec in fix.add:
        _mount(ws, spec)
    for spec in fix.relink:
        _link(ws, spec)
    for spec in fix.regrant:
        _grant(spec)
    _save_meta(sandbox_name, specs, meta_root)


def _set_access(path: str, sid: str, grant: bool) -> None:
    sid_ptr = winapi.string_to_sid(sid)
    try:
        if grant:
            winapi.grant_sid_access(path, sid_ptr)
        else:
            winapi.remove_sid_access(path, sid_ptr)
    finally:
        winapi.kernel32.LocalFree(sid_ptr)


def _rmtree(path: Path) -> None:
    import shutil
    shutil.rmtree(path, ignore_errors=True)
