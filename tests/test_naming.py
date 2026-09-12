"""Sandbox name derivation, validation and collision suffixes.

Cases come from specs/tests/unit.md.  Tables rather than prose because a
wrong answer here is silently wrong: a name that differs from intent
still produces a working sandbox, just not the one that was asked for.
"""

from __future__ import annotations

from pathlib import Path

import pytest

from sbx.errors import IdentityError
from sbx.identity import (
    MAX_NAME_LENGTH,
    _sanitise,
    sandbox_name,
    suffixed_name,
)


def project(directory: str) -> Path:
    return Path(r"C:\code") / directory


# ── Derivation, no --name given ──────────────────────────────


@pytest.mark.parametrize(
    "directory, expected",
    [
        ("sandbox", "sandbox"),                        # fits, unchanged
        ("my-app", "my-app"),                          # hyphens are legal
        ("MyProject", "myproject"),                    # lowercased
        ("windows-agent-sandbox", "windows-agen"),     # plain truncation
        ("reallylongsinglewordname", "reallylongsi"),  # no separator
        ("exactly12chr", "exactly12chr"),              # 12 is allowed
        ("thirteenchars", "thirteenchar"),             # 13 truncates
        ("my project", "my-project"),                  # space replaced
        ("my\uff0aproject", "my-project"),             # forbidden char
        ("-leading-dash", "leading-dash"),             # leading stripped
        ("trailing.", "trailing"),                     # may not end in .
        ("caf\u00e9", "caf"),                          # non-ASCII, then strip
    ],
)
def test_name_is_derived_from_the_project_directory(directory, expected):
    assert sandbox_name(project(directory)) == expected


def test_runs_of_replaced_characters_collapse_to_one_separator():
    """Goes through _sanitise rather than a Path: `/` is a path separator,
    so `my///project` cannot be the name of a real directory."""
    assert _sanitise("my///project") == "my-project"


@pytest.mark.parametrize("directory", ["---", "..."])
def test_a_directory_that_sanitises_to_nothing_is_refused(directory):
    with pytest.raises(IdentityError, match="--name"):
        sandbox_name(project(directory))


def test_a_drive_root_has_no_directory_name_to_derive_from():
    with pytest.raises(IdentityError, match="--name"):
        sandbox_name(Path("C:/"))


# ── Explicit names ───────────────────────────────────────────
#
# A name the user typed is validated, not rewritten: silently changing it
# would be worse than refusing, because the name becomes an account they
# will see in `net user`.


@pytest.mark.parametrize(
    "requested, expected",
    [
        ("alpha", "alpha"),
        ("Alpha", "alpha"),      # lowercasing is not a change of identity
        ("sbx-foo", "sbx-foo"),  # accepted as given, yielding sbx-sbx-foo
    ],
)
def test_a_valid_requested_name_is_accepted(requested, expected):
    assert sandbox_name(project("anything"), requested) == expected


def test_a_too_long_name_is_refused_and_says_the_limit():
    with pytest.raises(IdentityError, match=str(MAX_NAME_LENGTH)):
        sandbox_name(project("anything"), "thirteenchars")


def test_an_illegal_character_is_refused_and_named():
    with pytest.raises(IdentityError, match="'/'"):
        sandbox_name(project("anything"), "my/name")


def test_an_empty_name_is_refused():
    with pytest.raises(IdentityError):
        sandbox_name(project("anything"), "")


# ── Collision suffixes ───────────────────────────────────────


@pytest.mark.parametrize(
    "base, n, expected",
    [
        ("alpha", 2, "alpha2"),
        ("windows-agen", 2, "windows-age2"),
        ("windows-agen", 10, "windows-ag10"),
        ("reallylongsi", 2, "reallylongs2"),
        ("a", 2, "a2"),
    ],
)
def test_the_base_shortens_so_the_suffixed_name_still_fits(base, n, expected):
    assert suffixed_name(base, n) == expected


def test_a_suffixed_name_is_itself_a_valid_name():
    """It is offered to the user as a suggestion, so it has to survive the
    same validation as anything they could type instead."""
    for base in ("alpha", "windows-agen", "reallylongsi"):
        for n in (2, 10, 99):
            candidate = suffixed_name(base, n)
            assert sandbox_name(project("anything"), candidate) == candidate
