# TUI — Spec

Status: draft
Last updated: 2027-01-01

## Goal

Manage sandboxes from one fullscreen terminal screen — everything the CLI does, without remembering commands or paths.

## The logo

```
      █
▗█▀▀  █▛▀▙▖ ▝▚▄  ▄▛
 ▀▀█▖ █▌ █▌  ▗▟▀▜▄   ▖
▝▀▀▀  ▀▀▀▘ ▝▀▘   ▝▀▀▀
```

Shown at the top of every screen (`SBX` in the mockups below).

## Accent color

Role: the brand color, `#CA00B0`. Marks the logo, the frames, focus and keys, and nothing else.

- Paint the logo in the accent.
- Draw the screen border and every dialog border in the accent.
- Show focus as white text on an accent background: list rows, settings rows, buttons. Leave text fields on the default theme's focus look — typing on the accent is loud and hides the cursor.
- Show the key at the start of each key hint in bold accent (`Enter`, `x`, `Del`, `Ctrl+S`, `←/→`, `,`); the words after it stay in the default colors. Key = the hint's text up to its first space, one hint per double-space-separated part.
- Keep the accent off errors (`!` lines), `[modified]`, states and titles — it means brand and interaction, never status.

Notes:
- Contrast: white on accent 5.1:1; accent on black `#0C0C0C` 3.9:1 — below 4.5:1 for text, accepted for the bold keys; logo and borders need only 3:1.
- Terminals without 24-bit color show whatever basic color Terminal.Gui maps the accent to; no fallback of our own.

## Behaviour

### Mirror the CLI

Every CLI command except the hidden ones (main spec, CLI) has a TUI action, and the TUI uses the CLI's words for states, notices and errors (main spec, CLI):

| CLI command | TUI action |
| --- | --- |
| `sbx init` | New sandbox → Initialize a new config |
| `sbx start` | Enter on a sandbox; New sandbox → Start |
| `sbx stop` | `x` on a sandbox |
| `sbx status` | Sandbox settings → Sessions |
| `sbx list` | Main screen, orphaned profiles included |
| `sbx rm` | Del on a sandbox or an orphaned profile |
| `sbx rm --all` | sbx settings → Remove all sandboxes |
| `sbx update` | none — footer notice names `sbx update` ([distribution](../distribution/spec.md), Update check) |

### General

- Launch: `sbx` with no arguments opens the TUI. When stdin or stdout isn't a terminal, print the CLI help instead and exit 0.
- Look: Terminal.Gui v2's default theme, with the accent over it (see Accent color); mouse enabled.
- Exit: Ctrl+C quits from any screen. With unsaved config or settings changes, show the unsaved-changes confirm first (see Confirm dialog).
- Refresh: every 2 s, reload the list, each sandbox's state and the open config file — picks up changes made by the CLI, by hand or by sessions ending. Leave focus, input fields and unsaved edits alone.
- Long engine calls (pending install step, remove): show a progress line; keep the screen responsive.
- Scrolling: the main screen's rows and Sandbox settings scroll to keep the selection in view. While more lies above or below the visible part, show `▲ more` / `▼ more` at the right edge of its first / last visible row.

### Start

- Run every start check before handing over the terminal. Show a refusal as a modal dialog with the CLI's one-line message; Enter or Esc dismisses.
- On a running sandbox, show `sandbox already running. starting another session..` for 1 s, then hand over.
- Hand the terminal to the session exactly as `sbx start` does (main spec, Terminal) — the TUI process is the session's host until the shell exits. Keys typed before the shell appears are discarded.
- When the shell exits, come back on the main screen with `Session ended (exit N)` on the status line; a non-zero exit is normal.
- A session that fails to start: same dialog plus `[ View log ]` — opens the last 200 lines of the session's log in a scrollable view.
- Closing the terminal during a session ends the session and the TUI, as it does for `sbx start`.

## Screens

### Pending install step

No screen of its own: on launch with the install step pending, show `finishing sbx setup...` as a progress line, then the main screen ([distribution](../distribution/spec.md), Install step on first use). Missing-shell warnings (if any): a dialog, Enter or Esc dismisses. A platform refusal: a dialog, then the main screen.

### Main screen

```
┌────────────────────────────────────────────────────────────────┐
│  SBX                                                           │
│                                                                │
│  Sandboxes                                                     │
│                                                                │
│   [ my-project            ]               running (2 sessions) │
│   [ other                 ]                            stopped │
│   [ C:\old\thing          ]                     folder missing │
│   [ orphaned profile 3f9a1c2e ]                         orphan │
│   [+ New sandbox ]                                             │
│                                                                │
│  Enter start  x stop  s settings  Del remove                   │
│  , sbx settings                                                │
└────────────────────────────────────────────────────────────────┘
```

- Rows: the sandboxes in sbx's history, then orphaned profiles (profile folders without an entry — main spec, CLI); most recent start first.
- Name a sandbox by its sandbox name (main spec, Sandbox name), computed over the listed sandboxes.
- States as in `sbx list`: `running (<n> sessions)`, `stopped`, `folder missing`, `orphan`.
- Key hints follow the selected row: an orphaned profile offers only Del; `x` shows only on a running sandbox.

No sandboxes:

```
┌────────────────────────────────────────────────────────────────┐
│  SBX                                                           │
│                                                                │
│  Sandboxes                                                     │
│                                                                │
│   [no sandboxes]                                               │
│   [+ New sandbox ]                                             │
│                                                                │
│  , sbx settings                                                │
└────────────────────────────────────────────────────────────────┘
```

### New sandbox

Three steps: folder, config, ready. Nothing joins the list until the first start — as with `sbx start`.

#### 1. Folder

- Plain text field, prefilled with the current working directory.
- Refuse a folder that doesn't exist — `! Folder not found`.

```
┌────────────────────────────────────────────────────────────────┐
│  New sandbox — Project folder                              1/3 │
│                                                                │
│  Folder  [C:\code\my-project_____________________________]     │
│                                                                │
│  Enter to continue  Esc to go back                             │
└────────────────────────────────────────────────────────────────┘
```

#### 2a. Config — folder has no `.sbx/config.json`

Initialize writes `.sbx/config.json` with `sbx init`'s defaults right away; going back later leaves it in place, as `sbx init` would.

```
┌────────────────────────────────────────────────────────────────┐
│  New sandbox — Config                                      2/3 │
│                                                                │
│  No .sbx/config.json in C:\code\my-project                     │
│                                                                │
│   [ Initialize a new config ]                                  │
│   [ Use a config from another path ]                           │
│                                                                │
│  Enter to choose  Esc to go back                               │
└────────────────────────────────────────────────────────────────┘
```

#### 2b. Config — folder has `.sbx/config.json`

```
┌────────────────────────────────────────────────────────────────┐
│  New sandbox — Config                                      2/3 │
│                                                                │
│  Found C:\code\my-project\.sbx\config.json                     │
│                                                                │
│   [ Use this one ]                                             │
│   [ Choose a different path ]                                  │
│                                                                │
│  Enter to choose  Esc to go back                               │
└────────────────────────────────────────────────────────────────┘
```

#### 2c. Config — another path

- Refuse a file that doesn't exist — `! Config not found`.

```
┌────────────────────────────────────────────────────────────────┐
│  New sandbox — Config                                      2/3 │
│                                                                │
│  Config  [C:\configs\my-project.json_____________________]     │
│                                                                │
│  Enter to continue  Esc to go back                             │
└────────────────────────────────────────────────────────────────┘
```

Folder and config already in the list → `! Already in the list`; Enter goes to the main screen with that sandbox selected.

#### 3. Ready

- Summary line from the config file: shell, network, mount count, env var count. Invalid config → `! Config invalid: <parse error>` instead; Start stays available and refuses as `sbx start` would.
- Start: starts the sandbox (see Start); it joins the list.
- Edit settings: opens Sandbox settings on this config; Esc returns here.

```
┌────────────────────────────────────────────────────────────────┐
│  New sandbox — Ready                                       3/3 │
│                                                                │
│  Folder  C:\code\my-project                                    │
│  Config  C:\code\my-project\.sbx\config.json                   │
│          git-bash — Git Bash · none · 1 mount · 2 env vars     │
│                                                                │
│   [ Start ]          start it now; adds it to the list         │
│   [ Edit settings ]  edit the config first                     │
│                                                                │
│  Esc to go back                                                │
└────────────────────────────────────────────────────────────────┘
```

### Sandbox settings

- Sandbox: folder, config path, profile size. Not editable.
- Sessions: as `sbx status` — per session: `sbx` process PID, container PID, proxy port. Hidden when stopped.
- Config: read from the config file at its path; saved back to the same file.
  - Shell: ←/→ cycles every shell kind, shown as value and full name (main spec, Shell), e.g. `pwsh — PowerShell 7+`; ones not found on this machine marked `(not found)`.
  - Network: ←/→ cycles the presets.
  - Command: text field, the config's launch command (main spec, Launch command). Saved empty → the `command` key removed.
  - Mounts: columns source, mode, target. ←/→ on a mount switches `ro`/`rw`. Add and remove; no other in-place edit.
  - Environment: columns name, value. A string shows as is; a source as `file: <path>` or `env: <NAME>` — never what the source holds. Add and remove; no in-place edit.
  - Workarounds (experimental): one row per workaround (main spec, Workarounds), in that list's order — `[x]` on or `[ ]` off, the name, a short purpose (table below). ←/→ or Space on a row turns it on or off. Saved: `workarounds` = the ones on, in that order; none on → the key removed.
- Any change marks the section `Config [modified]`. Ctrl+S saves: 2-space indent, keys the TUI doesn't know kept. Esc with unsaved changes → unsaved-changes confirm.
- Changes apply to sessions started after saving.

```
┌────────────────────────────────────────────────────────────────┐
│  Sandbox settings — my-project            running (2 sessions) │
│                                                                │
│  Sandbox                                                       │
│    Folder   C:\code\my-project                                 │
│    Config   C:\code\my-project\.sbx\config.json                │
│    Profile  240 MB                                             │
│                                                                │
│  Sessions                                                      │
│    sbx PID 4120   container PID 9312   proxy port 51234        │
│    sbx PID 7788   container PID 9840   proxy port 51290        │
│                                                                │
│  Config                                                        │
│    Shell    < git-bash — Git Bash >                            │
│    Network  < claude-api-only >                                │
│    Command  [claude_______________________________]            │
│    Mounts                                                      │
│      source                          mode  target              │
│      .                               rw                        │
│      ~/.ssh                          ro    @profile/.ssh       │
│      [+ Add mount ]                                            │
│    Environment                                                 │
│      CLAUDE_CODE_OAUTH_TOKEN         file: ~/.sbx/claude-token │
│      DOTNET_CLI_TELEMETRY_OPTOUT     1                         │
│      [+ Add variable ]                                         │
│    Workarounds (experimental)                                  │
│      [x] wait-named-pipe     MSBuild and Roslyn named pipes    │
│      [ ] find-named-pipe     Visual Studio ServiceHub          │
│      [ ] vs-common-registry  Visual Studio sign-in packages    │
│      [ ] vs-unicode-output   VS C++ full links (link.exe)      │
│      [ ] intel-z7            Intel compiler debug info         │
│      [x] claude-voice        Claude Code /voice                │
│                                                                │
│  Changes apply to sessions started after saving                │
│  ←/→ change  a add  Del remove  Ctrl+S save  Esc back          │
└────────────────────────────────────────────────────────────────┘
```

Workaround purposes, as the rows show them:
| workaround | purpose shown |
| --- | --- |
| `wait-named-pipe` | MSBuild and Roslyn named pipes |
| `find-named-pipe` | Visual Studio ServiceHub |
| `vs-common-registry` | Visual Studio sign-in packages |
| `vs-unicode-output` | VS C++ full links (link.exe) |
| `intel-z7` | Intel compiler debug info |
| `claude-voice` | Claude Code /voice |

A workaround added to the main spec gets a row and a purpose here.

Add mount (`a` on Mounts, or Enter on `+ Add mount`):
- Refuse, with the reason in the dialog: a source that doesn't exist; a target not starting with `@profile/` or `@session/`, or containing `..`; a source or target already in the list.

```
┌────────────────────────────────────────────────────────────────┐
│  Add mount                                                     │
│                                                                │
│  Source  [C:\Users\me\.ssh__________________________]          │
│  Mode    < ro >                                                │
│  Target  [@profile/.ssh_____________________________]          │
│          optional — where it appears in the sandbox profile    │
│                                                                │
│  Enter to add  Esc to cancel                                   │
└────────────────────────────────────────────────────────────────┘
```

Add variable (`a` on Environment, or Enter on `+ Add variable`):
- Kind: `string`, `file`, `env` (main spec, Environment variables). Under `string`, show `Give tokens through file or env, never as a string`.
- Refuse, with the reason: an empty name or one containing `=`; a name already in the list.

```
┌────────────────────────────────────────────────────────────────┐
│  Add variable                                                  │
│                                                                │
│  Name   [GH_TOKEN___________________________________]          │
│  Kind   < env >                                                │
│  Value  [GH_TOKEN___________________________________]          │
│         host env var to read at each start                     │
│                                                                │
│  Enter to add  Esc to cancel                                   │
└────────────────────────────────────────────────────────────────┘
```

Config file missing or invalid — Config section replaced by the error until the file is restored or fixed (`! Config invalid: <parse error>` for invalid JSON):

```
┌────────────────────────────────────────────────────────────────┐
│  Sandbox settings — my-project                         stopped │
│                                                                │
│  Sandbox                                                       │
│    Folder   C:\code\my-project                                 │
│    Config   C:\configs\missing.json                            │
│    Profile  240 MB                                             │
│                                                                │
│  ! Config not found: C:\configs\missing.json                   │
│                                                                │
│  Esc to go back                                                │
└────────────────────────────────────────────────────────────────┘
```

### sbx settings

- Launch command: text field, the user settings' `command` (main spec, User settings), read from `settings.json` in the data folder. Under it: `runs in every session; replaces a config's command`.
- Focus on open: the Launch command field; Tab / ↓ moves to Remove all sandboxes.
- Any change marks the title `Settings [modified]`. Ctrl+S saves: an empty field removes the `command` key; 2-space indent, other keys kept; creates the file when missing. Esc with unsaved changes → unsaved-changes confirm.
- Settings file invalid → `! Settings invalid: <reason>` in place of the field and its hint; Remove all sandboxes still works.
- Changes apply to sessions started after saving.

```
┌────────────────────────────────────────────────────────────────┐
│  Settings                                                      │
│                                                                │
│  Launch command  [claude______________________________]        │
│                  runs in every session; replaces a config's    │
│                  command                                       │
│                                                                │
│   [ Remove all sandboxes ]                                     │
│                                                                │
│  To uninstall sbx:                                             │
│  Settings > Apps > sbx                                         │
│                                                                │
│  Ctrl+S save  Esc back                                         │
└────────────────────────────────────────────────────────────────┘
```

### Confirm dialog

Role: one modal yes/no dialog shared by every confirmation.

- Layout: centred box, title, one- or two-line message, buttons in a row, key hints.
- Keys: ←/→ or Tab move between buttons, Enter presses the focused one, Esc = Cancel.
- Focus: Cancel on open — a stray Enter never deletes anything.

```
┌──────────────────────────────────────────────────┐
│  Remove my-project?                              │
│                                                  │
│  Deletes its sandbox profile (240 MB); logins    │
│  made inside the sandbox go with it.             │
│                                                  │
│   [ Cancel ]   [ Remove ]                        │
│                                                  │
│  Enter to choose  Esc to cancel                  │
└──────────────────────────────────────────────────┘
```

| trigger | title | message | buttons (Cancel focused first) |
| --- | --- | --- | --- |
| Del on a stopped sandbox | Remove `<name>`? | Deletes its sandbox profile (`<size>`); logins made inside the sandbox go with it. Project files and config are not touched. | Cancel, Remove |
| Del on a running sandbox | Remove `<name>`? | Ends its `<n>` running sessions, then deletes its sandbox profile (`<size>`). | Cancel, Remove |
| Del on an orphaned profile | Remove orphaned profile `<id>`? | Deletes the profile folder (`<size>`). No sandbox refers to it. | Cancel, Remove |
| Remove all sandboxes | Remove all sandboxes? | Ends every session, then deletes all `<n>` sandbox profiles (orphans included). Project files and configs are not touched. | Cancel, Remove all |
| Esc or Ctrl+C in Sandbox settings with unsaved changes | Unsaved changes | Save changes to `<config path>`? | Cancel, Discard, Save |
| Esc or Ctrl+C in sbx settings with unsaved changes | Unsaved changes | Save changes to `<settings path>`? | Cancel, Discard, Save |

- After a remove: stay on the main screen, select the next row.
- A remove that hits a locked file: show the CLI's message in a dialog; the row stays.
- After remove all: the main screen.

## Testing

- Flows: xUnit tests against a fake engine, driving the TUI headless with Terminal.Gui's test driver — every key binding, screen transition, dialog and engine call above.
- Layout: one text snapshot of the screen per screen and dialog state, at 80×24. Baselines are generated during implementation and reviewed afterwards.
- Accent: per use in Accent color, one test reads the drawn colors at a sample cell — logo, screen border, dialog border, focused row, focused button, a hint key and the word after it; a focused text field and an error line have no accent.
- Real machine: one system test drives the installed TUI in a ConPTY through the pending install step, new sandbox, start, stop and remove.

## Follow-ups

- Path autocomplete in path inputs (project folder, config path, mount source, `file` source) — like Claude Code's path completion.
