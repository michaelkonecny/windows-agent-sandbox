from __future__ import annotations

import json
import logging
import os
import sys
import tempfile
from pathlib import Path
from typing import Callable

from sbx import winapi
from sbx.errors import ElevationError

log = logging.getLogger(__name__)

_OPERATIONS: dict[str, Callable] = {}


def register(name: str):
    def decorator(fn: Callable) -> Callable:
        _OPERATIONS[name] = fn
        return fn
    return decorator


def _exclusive_temp_file(suffix: str) -> Path:
    """Create an empty temp file that is ours and did not exist before.

    mkstemp opens with O_EXCL, so unlike mktemp there is no window between
    choosing the name and creating it for another process to plant
    something there. Worth the care here: the elevated helper performs
    whichever privileged operation the args file names, so whoever
    controls that file controls what runs as administrator.
    """
    handle, name = tempfile.mkstemp(suffix=suffix, prefix="sbx-elevate-")
    os.close(handle)
    return Path(name)


def run_elevated(operation: str, args: dict | None = None) -> dict:
    args = args or {}

    args_path = _exclusive_temp_file(".json")
    result_path = _exclusive_temp_file(".json")

    try:
        args_path.write_text(
            json.dumps({"operation": operation, "args": args}),
            encoding="utf-8",
        )
        result_path.write_text("", encoding="utf-8")

        python = sys.executable
        params = f'-m sbx _elevate "{args_path}" "{result_path}"'

        handle = winapi.shell_execute_elevated(python, params)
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


@register("install_infrastructure")
def _op_install_infrastructure(**kwargs) -> dict:
    """The machine-wide half of install: the group, then the rules.

    The group first — the rules are scoped to its SID, so it has to exist
    before they can name it.
    """
    from sbx.identity import create_sandbox_group, sandbox_group_sid
    from sbx.network import install_wfp_rules

    create_sandbox_group()
    install_wfp_rules(sandbox_group_sid(), kwargs["proxy_port"])
    return {"created": True}


@register("create_account")
def _op_create_account(**kwargs) -> dict:
    from sbx.identity import create_account

    return {"account": create_account(kwargs["name"])}


@register("delete_account")
def _op_delete_account(**kwargs) -> dict:
    from sbx.identity import delete_account

    delete_account(kwargs["name"])
    return {"deleted": True}


@register("create_mounts")
def _op_create_mounts(**kwargs) -> dict:
    from sbx.mounts import MountSpec, create as mounts_create
    specs = [
        MountSpec(
            source=Path(s["source"]),
            target=s["target"],
            account=s["account"],
        )
        for s in kwargs["specs"]
    ]
    mounts_create(kwargs["sandbox_name"], specs)
    return {"created": True}


@register("destroy_mounts")
def _op_destroy_mounts(**kwargs) -> dict:
    from sbx.mounts import destroy as mounts_destroy
    mounts_destroy(kwargs["sandbox_name"])
    return {"destroyed": True}


@register("uninstall_cleanup")
def _op_uninstall_cleanup(**kwargs) -> dict:
    from sbx.identity import delete_sandbox_group, sweep_leftover_profiles
    from sbx.network import uninstall_wfp_rules

    uninstall_wfp_rules()
    # Accounts are swept by the engine, which can take each one's mounts
    # away first. What is left here is profiles whose account has already
    # gone, and so have no mounts anyone still records.
    swept = sweep_leftover_profiles()
    delete_sandbox_group()
    return {"uninstalled": True, "swept": swept}


@register("grant_paths")
def _op_grant_paths(**kwargs) -> dict:
    """Grant an account or group read+execute on some paths.

    Used by the test fixtures to give the sandbox group what a runner
    needs — the Python installation and the repo — rather than repeating
    a recursive icacls per sandbox account.
    """
    import subprocess

    trustee = kwargs["trustee"]
    for path in kwargs.get("paths", []):
        subprocess.run(
            ["icacls", path, "/grant", f"{trustee}:(OI)(CI)RX", "/T"],
            check=True, capture_output=True, text=True,
        )
    return {"granted": True}
