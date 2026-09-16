"""The proxy port is fixed, not ephemeral.

The WFP allow rule names it, so a port chosen afresh at each proxy start
would stop matching after any restart — silently, and in the direction
that leaves every sandbox with no network while the rule still reads
correctly. Verifies: Network mechanism → Proxy port.
"""

from __future__ import annotations

import json
import socket

import pytest

from sbx import proxy
from sbx.errors import ProxyError

# Where Windows' dynamic port range starts on a default install.
DYNAMIC_PORT_RANGE_START = 49152


@pytest.fixture
def settings(tmp_path, monkeypatch):
    monkeypatch.setenv("LOCALAPPDATA", str(tmp_path))
    monkeypatch.setattr(proxy, "SETTINGS_FILE", tmp_path / "sbx" / "settings.json")
    return tmp_path / "sbx" / "settings.json"


# ── The default ──────────────────────────────────────────────


def test_the_default_is_below_the_dynamic_port_range():
    """Which is why no reservation is needed: Windows never hands out a
    port below the range, so nothing can be given it by accident."""
    assert proxy.DEFAULT_PROXY_PORT < DYNAMIC_PORT_RANGE_START


def test_the_default_applies_when_nothing_is_configured(settings):
    assert not settings.exists()
    assert proxy.proxy_port() == proxy.DEFAULT_PROXY_PORT


# ── The override ─────────────────────────────────────────────


def test_a_configured_port_is_used(settings):
    proxy.set_proxy_port(9100)
    assert proxy.proxy_port() == 9100


def test_the_port_survives_being_written_and_read_back(settings):
    proxy.set_proxy_port(9100)
    assert json.loads(settings.read_text())["proxy_port"] == 9100


def test_a_damaged_settings_file_falls_back_to_the_default(settings):
    """Refusing to start over a stray byte would be worse than the
    default: the default is what install used unless told otherwise."""
    settings.parent.mkdir(parents=True, exist_ok=True)
    settings.write_text("{not json", encoding="utf-8")
    assert proxy.proxy_port() == proxy.DEFAULT_PROXY_PORT


@pytest.mark.parametrize("port", [0, -1, 65536, 70000])
def test_an_impossible_port_is_refused(settings, port):
    with pytest.raises(ProxyError):
        proxy.set_proxy_port(port)


def test_a_port_inside_the_dynamic_range_is_allowed_but_warned(settings, caplog):
    """Not refused — it is the user's machine — but it is the one choice
    Windows can hand to something else, so say so."""
    import logging

    with caplog.at_level(logging.WARNING, logger="sbx.proxy"):
        proxy.set_proxy_port(50001)

    assert proxy.proxy_port() == 50001
    assert any("dynamic" in r.message for r in caplog.records), caplog.records


# ── Checking a port is free ──────────────────────────────────


def test_a_free_port_reads_as_free():
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        free = probe.getsockname()[1]
    assert proxy.port_is_free(free)


def test_a_bound_port_reads_as_taken():
    """Install checks this before baking the port into a firewall rule."""
    with socket.socket() as taken:
        taken.bind(("127.0.0.1", 0))
        taken.listen(1)
        assert not proxy.port_is_free(taken.getsockname()[1])


def test_checking_does_not_leave_the_port_bound():
    """Otherwise install would make the port look taken to the proxy it
    is about to allow."""
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        port = probe.getsockname()[1]

    assert proxy.port_is_free(port)
    assert proxy.port_is_free(port), "the check held the port open"


# ── The proxy really binds it ────────────────────────────────


@pytest.mark.integration
def test_the_proxy_binds_the_configured_port():
    """End to end: the firewall rule names this port, so a proxy that
    quietly came up elsewhere would be unreachable from every sandbox."""
    from sbx.network import _start_proxy

    expected = proxy.proxy_port()
    if not proxy.port_is_free(expected):
        pytest.skip(f"port {expected} is in use on this machine")

    control = _start_proxy()
    try:
        info = proxy.read_pid_file()
        assert info["proxy_port"] == expected, info
        # The control port stays ephemeral, and so stays outside the
        # allow rule: it takes register/deregister/stop unauthenticated.
        assert info["control_port"] != expected
    finally:
        try:
            control.stop()
        except (ConnectionError, OSError):
            pass
