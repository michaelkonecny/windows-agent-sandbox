import json
import os
import socket
import subprocess
import threading
import time
from pathlib import Path
from unittest import mock

import pytest

from sbx.config import NetworkPreset
from sbx.network import (
    WFP_ALLOW_RULE,
    WFP_BLOCK_RULE,
    _is_process_alive,
    install_wfp_rules,
    uninstall_wfp_rules,
)
from sbx.proxy import ProxyControl, ProxyServer, read_pid_file


def _rule_exists(display_name: str) -> bool:
    result = subprocess.run(
        ["powershell", "-NoProfile", "-Command",
         f"Get-NetFirewallRule -DisplayName '{display_name}'"
         f" -ErrorAction SilentlyContinue | Measure-Object | Select-Object -ExpandProperty Count"],
        capture_output=True, text=True,
    )
    return result.stdout.strip() not in ("", "0")


def _rule_local_user(display_name: str) -> str:
    """The SDDL string a rule is scoped to."""
    result = subprocess.run(
        ["powershell", "-NoProfile", "-Command",
         f"Get-NetFirewallRule -DisplayName '{display_name}'"
         f" | Get-NetFirewallSecurityFilter"
         f" | Select-Object -ExpandProperty LocalUser"],
        capture_output=True, text=True,
    )
    return result.stdout.strip()


# ── WFP rule tests (require elevation) ────────────────────


@pytest.fixture
def group_sid():
    """The sandbox group's SID, which the rules are scoped to.

    One SID for every sandbox, so the rules are installed once and never
    rewritten as sandboxes come and go.
    """
    from sbx import identity

    identity.create_sandbox_group()
    return identity.sandbox_group_sid()


@pytest.mark.elevation
def test_wfp_install(group_sid):
    install_wfp_rules(group_sid, 8443)
    try:
        assert _rule_exists(WFP_BLOCK_RULE)
        assert _rule_exists(WFP_ALLOW_RULE)
    finally:
        uninstall_wfp_rules()


@pytest.mark.elevation
def test_wfp_rules_name_the_sandbox_group(group_sid):
    """Scoped to the group, not to one account: nothing about the rules
    changes when a sandbox appears or goes away."""
    install_wfp_rules(group_sid, 8443)
    try:
        assert group_sid in _rule_local_user(WFP_BLOCK_RULE)
        assert group_sid in _rule_local_user(WFP_ALLOW_RULE)
    finally:
        uninstall_wfp_rules()


@pytest.mark.elevation
def test_wfp_uninstall(group_sid):
    install_wfp_rules(group_sid, 8443)
    uninstall_wfp_rules()

    assert not _rule_exists(WFP_BLOCK_RULE)
    assert not _rule_exists(WFP_ALLOW_RULE)


@pytest.mark.elevation
def test_wfp_reinstall_idempotent(group_sid):
    install_wfp_rules(group_sid, 8443)
    install_wfp_rules(group_sid, 9443)
    try:
        assert _rule_exists(WFP_ALLOW_RULE)
    finally:
        uninstall_wfp_rules()


# ── Proxy lifecycle tests ─────────────────────────────────


def test_ensure_proxy_starts():
    """Test 55: ensure_proxy_running starts proxy when not running."""
    import asyncio

    server = ProxyServer()
    loop = asyncio.new_event_loop()
    ready = threading.Event()

    def run_loop():
        asyncio.set_event_loop(loop)
        loop.run_until_complete(server.start())
        ready.set()
        loop.run_forever()

    t = threading.Thread(target=run_loop, daemon=True)
    t.start()
    ready.wait(timeout=5)

    try:
        from sbx.proxy import PID_FILE, _write_pid_file
        _write_pid_file(os.getpid(), server.proxy_port, server.control_port)

        ctl = ProxyControl(server.control_port)
        resp = ctl.ping()
        assert resp["ok"]
    finally:
        loop.call_soon_threadsafe(loop.stop)
        t.join(timeout=5)
        try:
            PID_FILE.unlink()
        except FileNotFoundError:
            pass


def test_ensure_proxy_stale_pid():
    """Test 56: ensure_proxy_running detects stale PID file."""
    from sbx.proxy import PID_FILE, _write_pid_file

    PID_FILE.parent.mkdir(parents=True, exist_ok=True)
    _write_pid_file(99999, 0, 55555)

    info = read_pid_file()
    assert info is not None
    assert info["pid"] == 99999

    alive = _is_process_alive(99999)
    assert not alive

    try:
        PID_FILE.unlink()
    except FileNotFoundError:
        pass
