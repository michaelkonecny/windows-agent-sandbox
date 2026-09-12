from __future__ import annotations

import json
import logging
import os
import re
import secrets
import struct
from pathlib import Path

from sbx import winapi
from sbx.errors import IdentityError

log = logging.getLogger(__name__)

SANDBOX_USER = "sbx-user"

# Every sandbox account is this prefix plus the sandbox name.
ACCOUNT_PREFIX = "sbx-"

# Twelve keeps the account name at 16, inside the 20 characters a Windows
# account name allows. The remaining four are slack, not reserved: a
# collision suffix is applied within the 12 by shortening the base.
MAX_NAME_LENGTH = 12

# What a name may contain, which is exactly what sanitising can produce.
# Derivation and validation therefore agree: anything derivation would
# have rewritten is refused when the user types it instead.
_LEGAL = re.compile(r"[a-z0-9-]")


def account_name(name: str) -> str:
    """The local account a sandbox of this name runs as."""
    return f"{ACCOUNT_PREFIX}{name}"


def _sanitise(raw: str) -> str:
    """A legal name derived from arbitrary text, or "" if nothing survives.

    Lowercase, every other character replaced with `-`, runs collapsed,
    separators stripped from both ends. Truncation is plain rather than at
    a segment boundary: `windows-agent-sandbox` gives `windows-agen`, which
    is ugly but distinctive, where stopping at a boundary would give the
    generic and misleading `windows`.
    """
    cleaned = "".join(
        c if _LEGAL.fullmatch(c) else "-" for c in raw.lower()
    )
    cleaned = re.sub(r"-+", "-", cleaned).strip("-")
    # Stripped again after truncating: a cut that lands on a separator
    # would otherwise leave the name ending in one.
    return cleaned[:MAX_NAME_LENGTH].rstrip("-")


def _validate(name: str) -> str:
    """A name the user typed, lowercased and checked, or a refusal.

    Lowercasing is not a change of identity — Windows account names are
    case-insensitive, so `Alpha` and `alpha` are the same account. Anything
    else is refused rather than rewritten: the name becomes an account the
    user will see in `net user`, so silently altering it is worse than
    saying no.
    """
    name = name.lower()
    if not name:
        raise IdentityError("sandbox name is empty")
    if len(name) > MAX_NAME_LENGTH:
        raise IdentityError(
            f"sandbox name '{name}' is longer than {MAX_NAME_LENGTH} "
            f"characters"
        )
    for c in name:
        if not _LEGAL.fullmatch(c):
            raise IdentityError(
                f"sandbox name '{name}' contains '{c}', which is not "
                f"allowed; use letters, digits and '-'"
            )
    return name


def sandbox_name(project_path: Path | str, requested: str | None = None) -> str:
    """The name a sandbox will carry, derived or validated.

    With `requested`, validates what the user gave. Without it, derives one
    from the project directory. Collisions are the engine's to resolve —
    see Sandbox name in the project spec.
    """
    if requested is not None:
        return _validate(requested)

    derived = _sanitise(Path(project_path).name)
    if not derived:
        raise IdentityError(
            f"cannot derive a sandbox name from {project_path}; "
            f"pass --name"
        )
    return derived


def suffixed_name(base: str, n: int) -> str:
    """`base` with `n` appended, shortened so the result still fits.

    Offered as a prefilled suggestion when a name collides, so it has to
    be a name the user could have typed themselves.
    """
    suffix = str(n)
    return base[:MAX_NAME_LENGTH - len(suffix)] + suffix


def _credentials_path() -> Path:
    return Path(os.environ.get("LOCALAPPDATA", "")) / "sbx" / "credentials.json"


def generate_sid() -> str:
    subs = struct.unpack("<IIII", os.urandom(16))
    return f"S-1-42-{subs[0]}-{subs[1]}-{subs[2]}-{subs[3]}"


def store_credentials(
    username: str, password: str, path: Path | None = None
) -> None:
    creds = json.dumps(
        {"username": username, "password": password}
    ).encode("utf-8")
    encrypted = winapi.dpapi_protect(creds)
    creds_path = path or _credentials_path()
    creds_path.parent.mkdir(parents=True, exist_ok=True)
    creds_path.write_bytes(encrypted)


def get_credentials(path: Path | None = None) -> tuple[str, str]:
    creds_path = path or _credentials_path()
    if not creds_path.exists():
        raise IdentityError(f"credentials not found at {creds_path}")
    encrypted = creds_path.read_bytes()
    try:
        decrypted = winapi.dpapi_unprotect(encrypted)
    except OSError as e:
        raise IdentityError(f"failed to decrypt credentials: {e}")
    data = json.loads(decrypted.decode("utf-8"))
    return data["username"], data["password"]


def install_user(credentials_path: Path | None = None) -> str:
    password = secrets.token_urlsafe(32)
    try:
        created = winapi.create_user(SANDBOX_USER, password)
    except OSError as e:
        raise IdentityError(f"failed to create user {SANDBOX_USER}: {e}")

    if created:
        log.info("created user %s", SANDBOX_USER)
    else:
        winapi.set_user_password(SANDBOX_USER, password)
        log.info("user %s already exists, password reset", SANDBOX_USER)

    store_credentials(SANDBOX_USER, password, credentials_path)
    return SANDBOX_USER


def uninstall_user(credentials_path: Path | None = None) -> None:
    try:
        winapi.delete_user(SANDBOX_USER)
    except OSError as e:
        raise IdentityError(f"failed to delete user {SANDBOX_USER}: {e}")

    creds_path = credentials_path or _credentials_path()
    if creds_path.exists():
        creds_path.unlink()
    log.info("removed user %s", SANDBOX_USER)
