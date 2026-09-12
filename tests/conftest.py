import sys
import uuid
from pathlib import Path

import pytest

from sbx import identity, winapi
from sbx.store import Store

REPO_ROOT = Path(__file__).parent.parent


@pytest.fixture
def store_path(tmp_path):
    return tmp_path / "store" / "sandboxes.json"


@pytest.fixture
def store(store_path):
    return Store(store_path)


def pytest_runtest_setup(item):
    if "elevation" in item.keywords and not winapi.is_elevated():
        pytest.skip("requires admin privileges")


@pytest.fixture(scope="session")
def sandbox_group_ready():
    """The sandbox group, able to reach what a runner needs to start.

    Granted to the group rather than to each account: every sandbox
    account is a member, and a recursive icacls over a Python
    installation is far too slow to repeat for every test's account.
    """
    if not winapi.is_elevated():
        pytest.skip("preparing the sandbox group needs admin privileges")

    identity.create_sandbox_group()

    import subprocess

    for path in (str(Path(sys.executable).parent), str(REPO_ROOT)):
        subprocess.run(
            ["icacls", path, "/grant",
             f"{identity.SANDBOX_GROUP}:(OI)(CI)RX", "/T"],
            check=True, capture_output=True, text=True,
        )
    return identity.SANDBOX_GROUP


@pytest.fixture
def sandbox_account(sandbox_group_ready):
    """A real account for one sandbox, removed again afterwards.

    Yields the sandbox name; the account is sbx-<name>.  Every test gets
    its own, because the account *is* the sandbox's identity now — its
    credentials, its profile and its mount ACEs are all keyed by it.
    """
    name = f"t{uuid.uuid4().hex[:7]}"
    identity.create_account(name)
    try:
        yield name
    finally:
        identity.delete_account(name)
