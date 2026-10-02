# Tests — TUI

Written during `/afk` from the spec's Testing section; decisions in `specs/afk-log.md`.

Flows are Pilot tests (`App.run_test()`) against `FakeEngine` — no UAC, no real sandboxes. `FakeEngine` records every call, keeps sandboxes in memory, and can be scripted to raise (`ElevationCancelled`, `SandboxError`) or to call `on_elevate`.

## Engine and CLI prerequisites

- E1 — `run_elevated` raises `ElevationCancelled` when `ShellExecuteEx` fails with `ERROR_CANCELLED`; other failures stay `ElevationError`.
- E2 — `prepare_start` on a stopped sandbox with drifted mounts calls `repair_mounts` once, launches nothing, returns `attaching=False`.
- E3 — `prepare_start` on a running sandbox skips repair, returns `attaching=True` and `mounts_differ` per `mounts.differs`.
- E4 — `prepare_start` refuses (no record / not installed / missing shell / missing mount source) before any elevation.
- E5 — `on_elevate` is called with the operation name before each `run_elevated`.
- E6 — `sbx start` prints the attach notice only when `attaching`; exit code and runner-failure message unchanged.
- E7 — bare `sbx` with stdin/stdout not a terminal prints help and exits 0; with both terminals it calls the TUI entry.
- E8 — console input pump returns within its poll interval once its stop flag is set, without any input arriving.
- E9 — `attach_session` with type-ahead bytes writes them to the session's input before relaying the console.

## Flows

Welcome and tool-wide settings
- F1 — not installed → Welcome; Install calls `engine.install` → main screen.
- F2 — install returning warnings → warnings dialog; Enter dismisses → main screen.
- F3 — install cancelled at UAC → stays on Welcome, status "Cancelled — needs admin approval"; Install again retries.
- F4 — `,` opens tool settings; Esc back to main.
- F5 — Uninstall → confirm with Cancel focused; Enter cancels, no engine call. Choosing Uninstall → `engine.uninstall` → Welcome.

Main screen
- F6 — list shows each sandbox with running/stopped (registered shown as stopped), then `+ New sandbox`; empty list shows `[no sandboxes]`.
- F7 — refresh: a sandbox added/removed/changed state in the engine appears within one refresh tick; the highlighted row stays.
- F8 — Enter on stopped sandbox → `prepare_start`, then `attach_session` inside suspend; resume → status "Session ended (exit N)" for N ≠ 0.
- F9 — Enter when `prepare_start` refuses → one-line message dialog; Esc dismisses; nothing launched.
- F10 — runner failure exit code → dialog with `View log`; View log shows the last 200 lines of the runner log.
- F11 — attaching → notice "Sandbox already running — opening another session" (plus mounts-differ warning when set) before hand-over.
- F12 — start with repair → `on_elevate("repair_mounts")` shows "Repairing mounts — asks for admin" overlay; cancelled → status "Cancelled — needs admin approval".
- F13 — x on a sandbox → `engine.stop(name)`.
- F14 — Del on stopped sandbox → confirm (stopped wording); Unregister → `engine.unregister`; focus moves to next sandbox.
- F15 — Del on running sandbox → confirm says "Ends its N running sessions…".
- F16 — s → sandbox settings for highlighted sandbox; Enter on `+ New sandbox` → wizard step 1.
- F17 — Ctrl+C on main quits.

New sandbox wizard
- F18 — step 1 prefilled with cwd; non-existent folder + Enter → `! Folder not found`, stays.
- F19 — folder with an existing sandbox → warning, Enter does nothing.
- F20 — folder without config → 2a; Initialize → name step; Enter registers: `init` then `register(folder, None, name)`; lands on main with new sandbox highlighted.
- F21 — Initialize path, register fails → created config file removed, message shown, stays on name step.
- F22 — folder with config → 2b; Use this one → name step showing that config path.
- F23 — Choose a different path / Use a config from another path → 2c; missing file → `! Config not found`; existing file → name step.
- F24 — name prefilled with folder name; taken name + Enter → `! A sandbox named X already exists`, no register call.
- F25 — Esc at each step goes back one step; Esc on step 1 → main. Nothing written.

Sandbox settings
- F26 — shows registration fields and config: shell, network, mounts as written in the file.
- F27 — ←/→ on Shell cycles all shell kinds, not-found marked `(not found)`; heading turns `Config [modified]`.
- F28 — ←/→ on Network cycles presets.
- F29 — a → Add mount; bad source / absolute target / `..` target → reason in dialog; valid → row added, modified.
- F30 — Del on a mount row removes it; modified.
- F31 — Ctrl+S writes 2-space JSON keeping unknown keys; `[modified]` goes away.
- F32 — Esc while modified → unsaved confirm (Cancel focused): Cancel stays, Discard leaves without writing, Save writes then leaves.
- F33 — Ctrl+C while modified → same dialog; Discard quits the app.
- F34 — missing config → `! Config not found: <path>`, config section hidden; restored file appears on next refresh.
- F35 — invalid JSON → `! Config invalid: <parse error>`.
- F36 — running sandbox → status shows running and `! Mount changes apply once all sessions end`.

Confirm dialog
- F37 — ←/→ and Tab move focus; Esc returns Cancel.

Type-ahead
- F38 — keys typed while start runs (incl. `s`, `x`, Enter, ↑) → "Starting <name>…" shown, no TUI action, and the session gets them as terminal bytes in order.
- F39 — refused start → the typed-ahead keys are discarded; the refusal dialog then takes keys as usual.
- F40 — key → bytes: printable characters, Enter, Tab, Backspace, Esc, arrows, Home/End, Ins/Del, PgUp/PgDn, F1–F12, Ctrl+letter.

Sandbox names
- F41 — name step: a 17-character name, a forbidden character, or a leading `.` → warning naming the rule, no register call; the folder-name prefill breaking a rule → same on Enter; fixing the name → registers.

## Snapshots (80×24)

One baseline each: welcome; main with sandboxes; main empty; main with status line; tool settings; confirm unregister (stopped, running); confirm uninstall; unsaved-changes; install warnings; start refusal; runner failure; log view; waiting overlay; attach notice; starting overlay; wizard 1 (plain, has-sandbox, not-found); 2a; 2b; 2c; 3 (plain, name taken, name breaks a rule); settings (plain, modified, running, missing, invalid); add mount (plain, error).

## System

- S1 (`tests/system/test_sys_tui.py`, test 130) — in a hosted cmd (ConPTY), run `sbx`; drive install, new sandbox (Initialize), start (type `exit`), stop, unregister, uninstall with keystrokes; after each step assert on `sbx list` / screen text.
