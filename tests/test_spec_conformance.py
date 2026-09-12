"""Behaviour the spec promises that had no code behind it.

Each of these was found by cross-checking specs/spec.md against the
implementation rather than by a failing test.
"""

from __future__ import annotations

from unittest import mock

from click.testing import CliRunner

from sbx.cli import main
from sbx.engine import Engine


# ── `sbx create` defaults to the project's own config ────────


def test_create_defaults_to_the_conventional_config_path():
    """The spec documents `sbx create [--name alias]` with no path, and
    every sibling command defaults its path argument."""
    with mock.patch.object(Engine, "create") as created:
        created.return_value = mock.Mock(name="sb", account="sbx-sb")
        result = CliRunner().invoke(main, ["create"])

    assert result.exit_code == 0, result.output
    assert created.call_args.args[0] == ".sandbox/config.json"


def test_create_still_accepts_an_explicit_path():
    with mock.patch.object(Engine, "create") as created:
        created.return_value = mock.Mock(name="sb", account="sbx-sb")
        result = CliRunner().invoke(main, ["create", "other/config.json"])

    assert result.exit_code == 0, result.output
    assert created.call_args.args[0] == "other/config.json"
