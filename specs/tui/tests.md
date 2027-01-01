# Tests — TUI

Project: `Sbx.Tests`. IDs: `T` flows, `L` layout, `S` system (in `specs/tests.md`).

Harness:
- Fake engine — an in-memory `IEngine`: records every call, keeps sandboxes, orphans and config files in memory, and can be scripted to throw (`StartRefused`, `SessionFailed`, `ProfileException` for a locked file) or to report live sessions.
- Driver — the TUI runs headless on Terminal.Gui's test driver; tests send keys and read the screen buffer. How Terminal.Gui v2 supports this is an open decision in the architecture — settle it before writing these tests.
- Hand-over — the fake engine's `RunSession` returns a scripted exit code instantly; the test asserts the TUI released and retook the terminal around it.

Rules:
- Assert on engine calls and visible text, never on widget internals.
- Use the main spec's and the CLI's wording verbatim where the TUI spec says so — a test fails if the wording drifts.

## Flows

Launch
- T1–T3. Retired with the Welcome screen — replaced by T41–T43 (`specs/distribution/tests.md`).
- T4. Ctrl+C on any screen → quits; in Sandbox settings or sbx settings with unsaved changes → unsaved-changes confirm first.

Main screen
- T5. Rows: sandboxes, most recent start first, then orphans; states `running (2 sessions)`, `stopped`, `folder missing`, `orphan`; empty → `[no sandboxes]`.
- T6. Naming: rows show the sandbox names (engine E73) — two folders named `app` → both shown by path; a uniquely named folder with two configs → folder name plus config file name.
- T7. Refresh: a sandbox added, removed or changing state in the fake engine shows within one 2 s tick; selection, focus and open inputs untouched.
- T8. Key hints follow the selection: orphan → only Del; `x` only on a running sandbox.
- T9. Enter on a stopped sandbox → `PrepareStart`, terminal handed over, `RunSession`; back on the main screen with `Session ended (exit 3)` for exit 3.
- T10. Enter when `PrepareStart` refuses → dialog with the refusal's message; Esc dismisses; `RunSession` not called.
- T11. Enter on a running sandbox → `sandbox already running. starting another session..` for 1 s (fake clock), then hand-over.
- T12. `SessionFailed` → dialog with the message and `[ View log ]`; View log shows the last 200 lines of the named log, scrollable.
- T13. Keys typed between Enter and the hand-over → never reach `RunSession` and trigger no TUI action.
- T14. `x` on a running sandbox → `Stop`.
- T15. `s` → Sandbox settings for the selection; Enter on `+ New sandbox` → New sandbox step 1; `,` → sbx settings; Esc back.

Remove
- T16. Del on a stopped sandbox → confirm with Cancel focused; Enter → no engine call. Choosing Remove → `Remove`; the next row selected.
- T17. Del on a running sandbox → message says it ends its N running sessions.
- T18. Del on an orphan → orphan wording; Remove → `RemoveOrphan(id)`.
- T19. Remove hits a locked file → dialog with the engine's message; the row stays.

New sandbox
- T20. Step 1 prefilled with the current folder; a folder that doesn't exist → `! Folder not found`, no step 2.
- T21. No `.sbx\config.json` → 2a; Initialize → `Init(folder)` called at once → step 3; Esc from step 3 leaves the file (no delete call).
- T22. Existing config → 2b; Use this one → step 3; Choose a different path → 2c.
- T23. 2c with a file that doesn't exist → `! Config not found`.
- T24. Folder and config already in the list → `! Already in the list`; Enter → main screen with that row selected.
- T25. Step 3 summary from the config file (shell full name, network, mount count, variable count); invalid config → `! Config invalid: <error>`, Start still offered.
- T26. Start → same path as T9; afterwards the sandbox is in the list.
- T27. Edit settings → Sandbox settings for that config; Esc → back on step 3.

Sandbox settings
- T28. Sandbox section: folder, config path, profile size; Sessions section lists each session's `sbx` PID, container PID and proxy port; hidden when stopped.
- T29. Shell ←/→ cycles every kind as `value — full name`; a kind the engine reports not found shows `(not found)`.
- T30. Network ←/→ cycles the presets.
- T46. Command field shows the config's `command` (empty when none); typing → `Config [modified]`; Ctrl+S → `SaveConfig` with the new command; emptied and saved → the document's command removed.
- T31. Mount row ←/→ switches `ro`/`rw`; Del removes the mount.
- T32. Add mount: source that doesn't exist, target under neither `@profile/` nor `@session/`, target with `..`, duplicate source or target → each refused with its reason in the dialog; valid (a `@session/` target included) → row added.
- T33. Add variable: empty name, name with `=`, duplicate name → refused with the reason; kind `string` shows the tokens hint; valid → row added, a source shown as `file: <path>` / `env: <NAME>`.
- T50. Workarounds rows: every workaround, in the main spec's order, with its purpose; those in the config's `workarounds` shown `[x]`, the rest `[ ]`. ←/→ and Space on a row each flip it and mark `Config [modified]`; Ctrl+S → the file's `workarounds` = the ones on, in the listed order; all turned off and saved → the key removed, other keys kept.
- T34. Any change → `Config [modified]`; Ctrl+S → `SaveConfig` with the edited document, marker gone.
- T35. Esc with unsaved changes → confirm: Cancel stays, Discard leaves without saving, Save saves then leaves.
- T36. Config file missing → `! Config not found: <path>`; invalid → `! Config invalid: <error>`; Config section hidden; fixed on disk → section back within one refresh tick.
- T37. Config file changed on disk while settings are open, no unsaved edits → new values shown within one tick; with unsaved edits → edits kept.

sbx settings
- T38. Remove all sandboxes → confirm with counts (orphans included); Remove all → `RemoveAll` → main screen.
- T39. Retired with the Uninstall action — replaced by T45 (`specs/distribution/tests.md`).
- T47. Launch command field focused on open, showing `OpenSettings`' command (empty when none) and the hint; Tab → Remove all sandboxes. Typing → `Settings [modified]`; Ctrl+S → `SaveSettings` with the new command, marker gone; emptied and saved → command removed.
- T48. Esc with unsaved settings changes → confirm `Save changes to <settings path>?`: Cancel stays, Discard leaves without saving, Save saves then leaves.
- T49. `OpenSettings` throws `ConfigException` → `! Settings invalid: <reason>` in place of the field; Remove all sandboxes still works.

Scrolling
- T40. More rows than fit on the main screen, or settings taller than the screen → `▼ more` on the last visible row; moving the selection past it scrolls; at the end `▲ more` on the first visible row and no `▼ more`. Everything fits → neither marker.

Accent color (read from the drawn cells)
- T51. Logo drawn in the accent.
- T52. Screen border and a dialog border drawn in the accent.
- T53. Focused main-screen row white on the accent; the others not; follows ↓.
- T54. Focused dialog button white on the accent; the other button not.
- T55. Focused Sandbox settings row white on the accent.
- T56. Hint keys (`Enter`, `Del`, `,`) bold in the accent; the word after a key not.
- T58. Message dialog (no log) hint reads `Enter to dismiss`, no `Esc`; `Enter` in the accent, the words after not.
- T57. No accent on a focused text field or on an error line (`! Folder not found`).

## Layout

One text snapshot of the 80×24 screen per state; baselines generated during implementation, reviewed afterwards.

- L1. Retired with the Welcome screen.
- L2. Main screen with every row state; empty main screen.
- L3. Each New sandbox step: 1, 1 with `! Folder not found`, 2a, 2b, 2c, 3, 3 with invalid config.
- L4. Sandbox settings running (with sessions, taller than the screen: `▼ more`), stopped, config not found, config invalid; Add mount and Add variable dialogs, each with an error line. Baselines regenerated with the Command row. The Workarounds rows sit below the first screen, so they don't change these baselines.
- L5. sbx settings; each confirm dialog in the TUI spec's table; refusal and `SessionFailed` dialogs; the log view. Baselines regenerated with the Launch command field.
- L7. sbx settings with a command and `Settings [modified]`; sbx settings with `! Settings invalid: <reason>`.
