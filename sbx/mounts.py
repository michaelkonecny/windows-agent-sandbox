from __future__ import annotations

import json
import logging
import os
from dataclasses import dataclass
from pathlib import Path

from sbx import winapi
from sbx.errors import MountError
from sbx.identity import account_name

log = logging.getLogger(__name__)

# Where Windows keeps local profiles, and so where a sandbox's home is.
USERS_ROOT = Path("C:/Users")


@dataclass
class MountSpec:
    source: Path    # absolute backing path
    target: str     # relative path under the sandbox's home
    account: str    # the account to grant on the backing path


def _home(sandbox_name: str, home_root: Path | None = None) -> Path:
    r"""A sandbox's home directory, where its mount targets appear.

    Targets sit directly in it: the account is already per-sandbox, so a
    further subdirectory would only push the mounts out of ~.  The
    directory must already exist — create logs the account on once first,
    or Windows diverts the real profile to sbx-<name>.<COMPUTERNAME>.
    """
    return (home_root or USERS_ROOT) / account_name(sandbox_name)


def _meta_dir(meta_root: Path | None = None) -> Path:
    return meta_root or (
        Path(os.environ.get("LOCALAPPDATA", "")) / "sbx" / "mounts"
    )


def _meta_path(sandbox_name: str, meta_root: Path | None = None) -> Path:
    return _meta_dir(meta_root) / f"{sandbox_name}.json"


def _save_meta(
    sandbox_name: str, entries: list[dict], meta_root: Path | None = None
) -> None:
    meta = _meta_path(sandbox_name, meta_root)
    meta.parent.mkdir(parents=True, exist_ok=True)
    meta.write_text(json.dumps(entries), encoding="utf-8")


def _load_meta(
    sandbox_name: str, meta_root: Path | None = None
) -> list[dict] | None:
    meta = _meta_path(sandbox_name, meta_root)
    if not meta.exists():
        return None
    return json.loads(meta.read_text(encoding="utf-8"))


def _account_sid(account: str) -> str:
    try:
        return winapi.lookup_account_sid(account)
    except OSError as e:
        raise MountError(f"account {account} not found: {e}")


def create(
    sandbox_name: str,
    specs: list[MountSpec],
    home_root: Path | None = None,
    meta_root: Path | None = None,
) -> None:
    """Create the bind links and grant the sandbox's account on the
    backing paths.  Requires elevation."""
    home = _home(sandbox_name, home_root)
    entries: list[dict] = []

    for spec in specs:
        target_path = home / spec.target
        target_path.mkdir(parents=True, exist_ok=True)

        # A mapping here means a previous destroy did not finish. Clear it
        # and say so — silently reusing it would hide the earlier failure.
        try:
            if winapi.remove_bind_link(str(target_path)):
                log.warning(
                    "removed a leftover bind link at %s; a previous destroy "
                    "of this sandbox did not complete", target_path,
                )
        except OSError as e:
            log.warning("could not clear %s: %s", target_path, e)

        try:
            winapi.create_bind_link(str(target_path), str(spec.source))
        except OSError as e:
            raise MountError(
                f"failed to create bind link {target_path} -> {spec.source}: {e}"
            )
        log.info("bind link %s -> %s", target_path, spec.source)

        # One ACE, for the sandbox's own account.  Nothing here is shared
        # between sandboxes, so nothing has to be reference-counted:
        # sandbox A's account appears on none of B's backing paths, which
        # is the whole of the isolation.
        sid_string = _account_sid(spec.account)
        sid_ptr = winapi.string_to_sid(sid_string)
        try:
            winapi.grant_sid_access(str(spec.source), sid_ptr)
        except OSError as e:
            winapi.remove_bind_link(str(target_path))
            raise MountError(f"failed to set ACL on {spec.source}: {e}")
        finally:
            winapi.kernel32.LocalFree(sid_ptr)
        log.info("granted %s access to %s", spec.account, spec.source)

        entries.append({
            "source": str(spec.source),
            "target": spec.target,
            "account": spec.account,
            # Recorded so teardown can revoke without resolving a name
            # that may by then be gone.
            "sid": sid_string,
        })

    _save_meta(sandbox_name, entries, meta_root)


def destroy(
    sandbox_name: str,
    home_root: Path | None = None,
    meta_root: Path | None = None,
) -> None:
    """Remove the bind links and revoke the ACEs.  Requires elevation."""
    info = _load_meta(sandbox_name, meta_root)
    home = _home(sandbox_name, home_root)

    for entry in info or []:
        target_path = home / entry["target"]
        try:
            winapi.remove_bind_link(str(target_path))
        except OSError as e:
            log.warning("failed to remove bind link %s: %s", target_path, e)

        sid_ptr = winapi.string_to_sid(entry["sid"])
        try:
            winapi.remove_sid_access(str(entry["source"]), sid_ptr)
        except OSError as e:
            log.warning(
                "failed to remove ACL from %s: %s", entry["source"], e
            )
        finally:
            winapi.kernel32.LocalFree(sid_ptr)

        _remove_target_dir(home, target_path)

    meta = _meta_path(sandbox_name, meta_root)
    if meta.exists():
        meta.unlink()


def _remove_target_dir(home: Path, target_path: Path) -> None:
    """Take away the empty directory create made, and any empty parents.

    Only ever rmdir, never a recursive delete: if the bind link above is
    somehow still live, a recursive delete would reach through it and take
    the backing files with it.  The home itself is left alone — it is the
    account's profile, and DeleteProfileW owns that.
    """
    path = target_path
    while path != home and path.is_relative_to(home):
        try:
            path.rmdir()
        except OSError as e:
            log.warning("left %s in place: %s", path, e)
            return
        path = path.parent


def verify(
    sandbox_name: str,
    home_root: Path | None = None,
    meta_root: Path | None = None,
) -> list[str]:
    """Check the bind links are intact.  Empty list means they are."""
    info = _load_meta(sandbox_name, meta_root)
    if not info:
        return ["no mount metadata found"]

    home = _home(sandbox_name, home_root)
    return [
        f"bind link missing: {home / entry['target']}"
        for entry in info
        if not (home / entry["target"]).exists()
    ]
