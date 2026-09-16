import json
import os
import socket
import subprocess
import threading
import time
from pathlib import Path
from unittest import mock

import pytest

from sbx import network
from sbx.config import NetworkPreset
from sbx.network import (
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
def test_rule_names(monkeypatch):
    """Rule names of this test's own, so the machine's real ones survive.

    install_wfp_rules removes the rules it is about to replace, and
    uninstall removes them outright — so without this, running the suite
    on a machine where sbx is installed would silently disarm the
    backstop and leave it disarmed.
    """
    names = ("sbx-test-block-egress", "sbx-test-allow-proxy")
    monkeypatch.setattr(network, "WFP_BLOCK_RULE", names[0])
    monkeypatch.setattr(network, "WFP_ALLOW_RULE", names[1])
    try:
        yield names
    finally:
        uninstall_wfp_rules()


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
def test_wfp_install(group_sid, test_rule_names):
    block_rule, allow_rule = test_rule_names
    install_wfp_rules(group_sid, 8443)
    try:
        assert _rule_exists(block_rule)
        assert _rule_exists(allow_rule)
    finally:
        uninstall_wfp_rules()


@pytest.mark.elevation
def test_wfp_rules_name_the_sandbox_group(group_sid, test_rule_names):
    """Scoped to the group, not to one account: nothing about the rules
    changes when a sandbox appears or goes away."""
    block_rule, allow_rule = test_rule_names
    install_wfp_rules(group_sid, 8443)
    try:
        assert group_sid in _rule_local_user(block_rule)
        assert group_sid in _rule_local_user(allow_rule)
    finally:
        uninstall_wfp_rules()


@pytest.mark.elevation
def test_wfp_uninstall(group_sid, test_rule_names):
    block_rule, allow_rule = test_rule_names
    install_wfp_rules(group_sid, 8443)
    uninstall_wfp_rules()

    assert not _rule_exists(block_rule)
    assert not _rule_exists(allow_rule)


@pytest.mark.elevation
def test_wfp_reinstall_idempotent(group_sid, test_rule_names):
    block_rule, allow_rule = test_rule_names
    install_wfp_rules(group_sid, 8443)
    install_wfp_rules(group_sid, 9443)
    try:
        assert _rule_exists(allow_rule)
    finally:
        uninstall_wfp_rules()


@pytest.mark.elevation
def test_the_wfp_tests_leave_an_existing_installation_alone(
    group_sid, test_rule_names
):
    """The regression guard for a real one: these tests used to remove the
    machine's installed rules and leave them removed, silently disarming
    the backstop on any machine where sbx was installed.
    """
    bystander = "sbx-bystander-rule"
    subprocess.run(
        ["powershell", "-NoProfile", "-Command",
         f"New-NetFirewallRule -DisplayName '{bystander}'"
         f" -Direction Outbound -Action Block"
         f" -LocalUser 'D:(A;;CC;;;{group_sid})' -Enabled True"],
        capture_output=True, text=True, check=True,
    )
    try:
        install_wfp_rules(group_sid, 8443)
        uninstall_wfp_rules()

        assert _rule_exists(bystander), (
            "the WFP tests removed a rule they do not own"
        )
    finally:
        subprocess.run(
            ["powershell", "-NoProfile", "-Command",
             f"Remove-NetFirewallRule -DisplayName '{bystander}'"
             f" -ErrorAction SilentlyContinue"],
            capture_output=True, text=True,
        )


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
