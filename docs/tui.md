# TUI

Run `sbx` with no arguments for a fullscreen terminal UI. It does everything the [CLI](cli.md) does, plus config and user settings editing, without remembering commands or paths. The mouse works too.

The focused row or button shows white on magenta; the key at the start of each hint at the bottom (`Enter`, `Del`, `Esc`…) is bold magenta. Text fields keep the plain focus look.

Ctrl+C quits from any screen.

## First run

Setup opens the TUI when it finishes. If sbx's one-time setup is still pending (e.g. right after an update), the TUI finishes it first, showing `finishing sbx setup...`. Missing-shell warnings, if any, show in a dialog afterwards.

When a newer release is out, a line above the key hints says so; run `sbx update` to install it.

## Main screen

Lists your sandboxes, most recently started first, with their state: `running (<n> sessions)`, `stopped`, `folder missing`, or `orphan` for an orphaned profile.

| key | action | CLI equivalent |
| --- | --- | --- |
| Enter | start a session | `sbx start` |
| `x` | stop every session (running sandboxes only) | `sbx stop` |
| `s` | open Sandbox settings | `sbx status`, plus config editing |
| Del | remove the sandbox or orphaned profile | `sbx rm` |
| `,` | open sbx settings | |

The list refreshes every 2 seconds, so changes made from the CLI or by sessions ending show up on their own.

Rows show each sandbox's name: the folder name; the full path when two folders share a name; plus the config file's name when several sandboxes share the folder.

## Starting a session

The TUI hands your terminal to the session, exactly like `sbx start`. When the shell exits you're back on the main screen with `Session ended (exit N)`. A start check that fails shows the same one-line message as the CLI; a session that fails to start also offers `View log`.

## New sandbox

`+ New sandbox` walks three steps:

1. Folder — the project folder; prefilled with the current folder.
2. Config — use the folder's `.sbx/config.json`, create a default one (as `sbx init`), or pick a config file elsewhere.
3. Ready — shows shell, network, mount and env var counts. Start it now, or Edit settings first.

The sandbox joins the list at its first start.

## Sandbox settings

Shows the sandbox's folder, config path and profile size, its running sessions, and its config for editing:

- Shell — ←/→ cycles the shells; ones not found on this machine are marked `(not found)`.
- Network — ←/→ cycles the presets.
- Command — the launch command (see [configuration](configuration.md), `command`); type to edit, empty it to remove.
- Mounts — `a` adds, Del removes, ←/→ switches `ro`/`rw`.
- Environment — `a` adds, Del removes. Sources show as `file: <path>` or `env: <NAME>`, never their content.
- Workarounds (experimental) — one row per workaround with its purpose, `[x]` when on; ←/→ or Space turns it on or off (see [configuration](configuration.md), `workarounds`).

Ctrl+S saves to the config file; keys the TUI doesn't know are kept. Esc goes back, asking first when there are unsaved changes. Changes apply to sessions started after saving.

## sbx settings

- Launch command — your user setting `command`, run in every session in place of a config's command (see [configuration](configuration.md), User settings). Type to edit; Ctrl+S saves it to `settings.json`, empty removes it. Esc asks first when there are unsaved changes. An invalid settings file shows its error here instead.
- Remove all sandboxes — as `sbx rm --all`.

To uninstall sbx, use Settings → Apps → sbx; the screen says so.

Every remove asks first, with Cancel focused — a stray Enter never deletes anything.
