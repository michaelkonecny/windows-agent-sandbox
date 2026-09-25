import pytest


def test_declined_uac_raises_cancelled(monkeypatch):
    """E1: ShellExecuteEx failing with ERROR_CANCELLED → ElevationCancelled."""
    from sbx.elevation import run_elevated
    from sbx.errors import ElevationCancelled, ElevationError

    def declined(file, params):
        raise OSError(None, "The operation was canceled by the user.", None, 1223)
    monkeypatch.setattr("sbx.winapi.shell_execute_elevated", declined)
    with pytest.raises(ElevationCancelled):
        run_elevated("ping")

    def broken(file, params):
        raise OSError(None, "Access is denied.", None, 5)
    monkeypatch.setattr("sbx.winapi.shell_execute_elevated", broken)
    with pytest.raises(ElevationError) as info:
        run_elevated("ping")
    assert not isinstance(info.value, ElevationCancelled)
