from __future__ import annotations

import json
import logging
import sys
import tempfile
from pathlib import Path
from typing import Callable

from sbx import winapi
from sbx.errors import ElevationCancelled, ElevationError

log = logging.getLogger(__name__)

ERROR_CANCELLED = 1223  # ShellExecuteEx: the user declined the UAC prompt

_OPERATIONS: dict[str, Callable] = {}


def register(name: str):
    def decorator(fn: Callable) -> Callable:
        _OPERATIONS[name] = fn
        return fn
    return decorator


def run_elevated(operation: str, args: dict | None = None) -> dict:
    args = args or {}

    args_path = Path(tempfile.mktemp(suffix=".json"))
    result_path = Path(tempfile.mktemp(suffix=".json"))

    try:
        args_path.write_text(
            json.dumps({"operation": operation, "args": args}),
            encoding="utf-8",
        )
        result_path.write_text("", encoding="utf-8")

        python = sys.executable
        params = f'-m sbx _elevate "{args_path}" "{result_path}"'

        try:
            handle = winapi.shell_execute_elevated(python, params)
        except OSError as e:
            if e.winerror == ERROR_CANCELLED:
                raise ElevationCancelled("cancelled — needs admin approval") from e
            raise ElevationError(f"elevation failed: {e}") from e
        winapi.wait_for_process(handle)
        winapi.close_handle(handle)

        raw = result_path.read_text(encoding="utf-8")
        if not raw.strip():
            raise ElevationError("elevated subprocess produced no output")

        result = json.loads(raw)
        if "error" in result:
            raise ElevationError(result["error"])

        return result.get("result", {})
    finally:
        args_path.unlink(missing_ok=True)
        result_path.unlink(missing_ok=True)


def execute(args_path: str, result_path: str) -> None:
    payload = json.loads(Path(args_path).read_text(encoding="utf-8"))
    operation = payload["operation"]
    op_args = payload.get("args", {})

    try:
        handler = _OPERATIONS.get(operation)
        if handler is None:
            raise ElevationError(
                f"unknown elevated operation: {operation}"
            )
        result = handler(**op_args)
        Path(result_path).write_text(
            json.dumps({"result": result}), encoding="utf-8"
        )
    except Exception as e:
        Path(result_path).write_text(
            json.dumps({"error": str(e)}), encoding="utf-8"
        )


@register("ping")
def _op_ping(**kwargs) -> dict:
    return {"pong": True}


@register("fail")
def _op_fail(**kwargs) -> dict:
    raise ElevationError("intentional failure")


@register("install")
def _op_install(**kwargs) -> dict:
    """Everything `sbx install` needs admin for: the sbx-users group, its
    runner grants and system-dir locks, the firewall rules naming it."""
    from sbx.identity import grant_runner_access, install_group, lock_system_dirs
    from sbx.network import install_wfp_rules
    from sbx.proxy import PROXY_PORT

    group_sid = install_group()
    grant_runner_access(group_sid)
    lock_system_dirs(group_sid)
    install_wfp_rules(group_sid, PROXY_PORT)
    return {"installed": True}


@register("grant_access")
def _op_grant_access(**kwargs) -> dict:
    import subprocess
    path = kwargs["path"]
    user = kwargs.get("user", "sbx-users")
    subprocess.run(
        ["icacls", path, "/grant", f"{user}:(OI)(CI)RX", "/T"],
        check=True, capture_output=True, text=True,
    )
    return {"granted": True}


def _mount_specs(specs: list[dict], account: str) -> list:
    from sbx.mounts import MountSpec
    sid = winapi.account_sid(account)
    return [MountSpec(source=Path(s["source"]), target=s["target"], account_sid=sid)
            for s in specs]


@register("register_sandbox")
def _op_register_sandbox(**kwargs) -> dict:
    """The sandbox's account and profile, then its mounts — all or nothing:
    a failure after the account exists deletes it again."""
    from sbx import mounts
    from sbx.identity import create_sandbox_account, delete_sandbox_account

    from sbx.identity import account_name, is_sbx_account

    name = kwargs["sandbox_name"]
    creds = Path(kwargs["credentials_path"]) if kwargs.get("credentials_path") else None
    leftover = account_name(name)
    if is_sbx_account(leftover):
        # A crashed unregister: take down its bind links before its account
        # (and profile, where they live) goes.
        old_profile = winapi.profile_path(winapi.account_sid(leftover))
        if old_profile is not None:
            try:
                mounts.destroy(name, workspace_root=old_profile)
            except Exception as e:
                log.warning("leftover mounts of %s: %s", name, e)
    account, profile = create_sandbox_account(name, creds)
    try:
        mounts.create(name, _mount_specs(kwargs["specs"], account), workspace_root=profile)
    except BaseException:
        delete_sandbox_account(account, creds)
        raise
    return {"account": account, "profile_path": str(profile)}


@register("repair_mounts")
def _op_repair_mounts(**kwargs) -> dict:
    from sbx.mounts import MountRepair, repair
    repair(kwargs["sandbox_name"], MountRepair.from_dict(kwargs["repair"]),
           workspace_root=Path(kwargs["workspace_root"]))
    return {"repaired": True}


@register("unregister_sandbox")
def _op_unregister_sandbox(**kwargs) -> dict:
    """Mounts, then the account with its profile and credentials. A legacy
    (shared-account) sandbox has no account of its own."""
    from sbx import mounts
    from sbx.identity import delete_sandbox_account

    mounts.destroy(kwargs["sandbox_name"], workspace_root=Path(kwargs["workspace_root"]))
    if kwargs.get("account"):
        creds = Path(kwargs["credentials_path"]) if kwargs.get("credentials_path") else None
        delete_sandbox_account(kwargs["account"], creds)
    return {"unregistered": True}


@register("uninstall_cleanup")
def _op_uninstall_cleanup(**kwargs) -> dict:
    """After every sandbox is unregistered: leftover sandbox accounts, the
    firewall rules, the group's grants and locks, the group, and the shared
    account of the restricted-token model if it's still there."""
    from sbx.identity import (
        LEGACY_USER, SANDBOX_GROUP, delete_sandbox_account, leftover_accounts,
        remove_legacy_user, revoke_runner_access, uninstall_group, unlock_system_dirs,
    )
    from sbx.network import uninstall_wfp_rules

    uninstall_wfp_rules()
    for account in leftover_accounts():
        delete_sandbox_account(account)
    if winapi.group_exists(SANDBOX_GROUP):
        group_sid = winapi.account_sid(SANDBOX_GROUP)
        revoke_runner_access(group_sid)
        try:
            unlock_system_dirs(group_sid)
        except OSError:
            pass
        uninstall_group()
    if winapi.user_exists(LEGACY_USER):
        revoke_runner_access(winapi.account_sid(LEGACY_USER))
        remove_legacy_user()
    return {"uninstalled": True}


@register("setup_test_env")
def _op_setup_test_env(**kwargs) -> dict:
    """Integration-test shortcut: the group with its runner grants, and one
    sandbox account. Returns the account."""
    from sbx.identity import (
        create_sandbox_account, grant_runner_access, install_group,
    )

    group_sid = install_group()
    grant_runner_access(group_sid)
    creds = Path(kwargs["credentials_path"]) if kwargs.get("credentials_path") else None
    account, profile = create_sandbox_account(kwargs["sandbox_name"], creds)
    return {"account": account, "profile_path": str(profile)}
