"""Prefilling a suggestion into the console, and refusing to guess.

The name a collision resolves to becomes an account, a profile and a set
of ACLs, so it is never allocated without the user pressing Enter on it.
Cases come from Console input prefill in specs/tests/unit.md; the
interactive path is covered by the system test.
"""

from __future__ import annotations

from pathlib import Path
from unittest import mock

import pytest
from click.testing import CliRunner

from sbx import winapi
from sbx.cli import main
from sbx.engine import Engine, NameCollision


# ── Console input prefill ────────────────────────────────────


def test_one_key_down_record_per_character():
    records = winapi.encode_console_prefill("ab2")

    assert len(records) == 3
    assert [r.Event.KeyEvent.UnicodeChar for r in records] == ["a", "b", "2"]
    assert all(r.EventType == winapi.KEY_EVENT for r in records)
    assert all(r.Event.KeyEvent.bKeyDown for r in records)


def test_record_count_equals_the_length_of_the_text():
    assert len(winapi.encode_console_prefill("alpha2")) == len("alpha2")


def test_no_enter_is_appended():
    """Accepting the suggestion is exactly that keypress, and it is the
    user's to make."""
    records = winapi.encode_console_prefill("alpha2")

    assert "\r" not in [r.Event.KeyEvent.UnicodeChar for r in records]
    assert "\n" not in [r.Event.KeyEvent.UnicodeChar for r in records]


def test_empty_text_yields_no_records():
    assert winapi.encode_console_prefill("") == []


# ── Refusing to guess with no console ────────────────────────


def _collision():
    return NameCollision("alpha", Path(r"C:\other\project"), "alpha2")


def test_without_a_console_create_fails_rather_than_prompting():
    with mock.patch.object(Engine, "create", side_effect=_collision()) as created:
        with mock.patch.object(winapi, "open_file", side_effect=OSError("no console")):
            result = CliRunner().invoke(main, ["create"])

    assert result.exit_code != 0
    # The same message the prompt would have carried, so a script gets
    # told what a person would have been told.
    assert "already used by" in result.output
    assert r"C:\other\project" in result.output
    assert created.call_count == 1, "it tried a second name on its own"


def test_without_a_console_the_suggestion_is_never_taken():
    """A name the user did not choose must not become an account."""
    with mock.patch.object(Engine, "create", side_effect=_collision()) as created:
        with mock.patch.object(winapi, "open_file", side_effect=OSError("no console")):
            CliRunner().invoke(main, ["create"])

    assert "alpha2" not in [c.args[1] for c in created.call_args_list]


# ── Prompting, with a console ────────────────────────────────


def test_the_suggestion_is_written_into_the_console_input_buffer():
    prefilled = []

    def record_prefill(handle, text):
        prefilled.append(text)

    with mock.patch.object(
        Engine, "create", side_effect=[_collision(), mock.Mock(name="sb", account="sbx-beta")]
    ) as created:
        with mock.patch.object(winapi, "open_file", return_value=1):
            with mock.patch.object(winapi, "close_handle"):
                with mock.patch.object(
                    winapi, "write_console_input", side_effect=record_prefill
                ):
                    with mock.patch("builtins.input", return_value="beta"):
                        result = CliRunner().invoke(main, ["create"])

    assert result.exit_code == 0, result.output
    assert prefilled == ["alpha2"]
    assert created.call_args_list[-1].args[1] == "beta"


def test_a_rejected_edit_asks_again():
    """Whatever comes back is validated like any other name."""
    from sbx.errors import IdentityError

    replies = iter(["my/name", "beta"])
    with mock.patch.object(
        Engine, "create",
        side_effect=[
            _collision(),
            IdentityError("sandbox name 'my/name' contains '/'"),
            mock.Mock(name="sb", account="sbx-beta"),
        ],
    ) as created:
        with mock.patch.object(winapi, "open_file", return_value=1):
            with mock.patch.object(winapi, "close_handle"):
                with mock.patch.object(winapi, "write_console_input"):
                    with mock.patch("builtins.input", lambda: next(replies)):
                        result = CliRunner().invoke(main, ["create"])

    assert result.exit_code == 0, result.output
    assert created.call_count == 3
    assert "contains" in result.output
