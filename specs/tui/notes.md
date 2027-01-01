# Implementation Notes — TUI

Deviations from `plan.md` / the spec, and follow-ups noticed during implementation.

## Deviations

Engine and CLI
- `Engine(on_elevate=callback)` — not in the architecture's engine contract. Called with the operation name right before each UAC prompt; only the engine knows whether start will repair mounts, so the TUI can't decide the overlay itself.
- `Engine.is_installed()`, `Engine.shell_found(kind)` — added so the TUI doesn't import identity/process (tui card: must not depend on modules below engine).
- `PreparedStart` also carries the loaded config and resolved shell path, so `run_session` doesn't re-read either.
- `Engine.start(on_attach=)` removed in favour of the architecture's `prepare_start` + `run_session`; tests 130/131/133/134 rewritten to it.
- `cli.attach_session(engine, prepared)` — session relay shared by `sbx start` and the TUI; the TUI imports it from cli.
- Console input pump now waits on CONIN$ (100 ms) with a stop flag instead of blocking in `ReadConsoleInput`. A parked reader outlived the session and, inside the TUI, would have eaten keystrokes after resume. Console handles are now closed after the session.

Screens
- Sketch brackets (`[ sandbox 1 ]`, `[+ New sandbox ]`) read as "selectable row": rendered as list rows with a highlight, no literal brackets. The sketches' `SBX` line is the logo.
- Hints for elevated actions say `(asks for admin)`, e.g. `Enter to register (asks for admin)`.
- `Session ended (exit N)` is shown for exit 0 too.
- `Config [modified]` clears when edits are reverted to what's on disk (compared, not flagged on first change).
- Add mount also refuses an empty source/target and a target already in the config (config parsing rejects duplicate targets anyway). Enter in Source moves to Target when Target is empty.
- New sandbox name step refuses an empty name (no message; Enter does nothing).
- Settings fits 80×24 with up to two mounts (plus the running warning); more mounts scroll.
- Type-ahead during start — a `Starting <name>…` overlay; keys map to VT bytes for common keys only (characters, Enter/Tab/Backspace/Esc, arrows, Home/End, Ins/Del, PgUp/PgDn, F1–F12, Ctrl+letter). Alt/Shift/Ctrl+arrow combinations are dropped.
- Stop (`x`) and unregister show `Stopped <name>` / `Unregistered <name>` on the status line — not in the spec.

Tests
- Snapshot fixtures live under `C:\sbx-tui-snapshots` (created and removed per test) so on-screen paths match on any machine.
- pytest-textual-snapshot pins syrupy 4.8, which pinned pytest to 8.4.2 (was 9.1.1). Added `pytest-asyncio` (`asyncio_mode = "auto"`).
- System test is 130 (`tests/system/test_sys_tui.py`); it uninstalls and reinstalls through the TUI, so it runs just before 80.

## Follow-ups

- Path autocomplete in path inputs — from the spec's Follow-ups.
- Stale `running` — `engine.list()` doesn't prune dead sessions (only `prepare_start` does), so a sandbox whose host `sbx start` was killed shows running in the TUI and `sbx list` until the next start. A pruning `list` would fix both.
- Folder step reads `engine.list()` on every keystroke to check for an existing sandbox — fine at current store sizes.
- Architecture contract (`Engine` signature) doesn't list `on_elevate`, `is_installed`, `shell_found` yet.
- "Provide config" choice list draws a border in a real terminal although its CSS says `border: none` — likely the focus style; not checked against the snapshot.

## Accent color

- Hint key = text up to the first space, as the spec says — so `Enter or Esc to dismiss` (message dialog) accents only `Enter`, not `Esc`. Follow-up if that reads wrong: reword the hint to `Enter  Esc to dismiss`, or widen the key rule.
- Logo still shows only on the main screen (as before); the spec's "top of every screen" is older than this change.
- Colors come from `GettingAttributeForRole` hooks in `Ui` (focus, accent text, border lines) and `KeyHints` draws its own runs; the theme itself is untouched.
