# The logo
```
      █
▗█▀▀  █▛▀▙▖ ▝▚▄  ▄▛
 ▀▀█▖ █▌ █▌  ▗▟▀▜▄   ▖
▝▀▀▀  ▀▀▀▘ ▝▀▘   ▝▀▀▀
```

The above logo should appear on the top on all screens. It's very nice.

# Behaviour

- Launch: `sbx` with no arguments opens the TUI. When stdin or stdout isn't a terminal, print the CLI help instead and exit 0.
- Look: Textual's default theme; mouse enabled.
- Exit: Ctrl+C quits from any screen. With unsaved sandbox settings, show the unsaved-changes confirm dialog first (see Confirm dialog).
- Refresh: every 2 s, reload the sandbox list and each sandbox's state (running/stopped) — picks up changes made by the CLI or by sessions ending. Leave focus, input fields and unsaved edits alone.
- Confirm: ask before unregister and uninstall, and before leaving sandbox settings with unsaved changes (see Confirm dialog).
- Start (Enter on a sandbox): the TUI suspends and hands the terminal to the sandboxed shell, exactly as `sbx start` does. When the shell exits, the TUI resumes on the main screen.
- Type-ahead: from Enter until the hand-over, show "Starting <name>…" and pass every key typed to the shell once it starts, in order — as `sbx start` does. Those keys never trigger TUI actions; Ctrl+C still quits. A refused start discards them.
- Admin prompts (install, uninstall, register, unregister, start with mount repair):
  - Label each such action "(asks for admin)". Start only knows once its check has run — show "Repairing mounts — asks for admin" then.
  - Show a "Waiting for admin approval…" overlay while the UAC prompt is open; keep the screen responsive.
  - On decline, stay on the same screen with "Cancelled — needs admin approval". Nothing changed; pressing the action again retries.
  - Wait indefinitely on an unanswered prompt — the TUI can't cancel UAC.
- Start errors:
  - Run all start checks (and any mount repair) before handing over the terminal.
  - Show a refusal (not installed, missing mount source, shell not found) as a modal dialog with a one-line message; Enter or Esc dismisses.
  - Show a runner failure, after the TUI resumes, in the same dialog plus `[ View log ]` — opens the last 200 lines of `C:\Users\Public\sbx-runner.log` in a scrollable view.
  - On attach, show "Sandbox already running — opening another session" for 1 s, plus a mounts-differ warning when the config's mounts changed, then hand over.
  - Treat a non-zero shell exit as normal — show "Session ended (exit N)" on the main screen's status line.

# Screens

## Welcome (not installed)

```
┌──────────────────────────────┐
│  SBX                         │
│                              │
│   [ Install ]                │
│                              │
│  Ctrl+C to exit              │
└──────────────────────────────┘
```

After install: show missing-shell warnings (if any) in a dialog, Enter or Esc dismisses; then go to the main screen.

## Main screen 

```
┌────────────────────────────────────────────────────────────────┐
│  SBX                                                           │
│                                                                │
│  Existing sandboxes                                            │
│                                                                │
│   [ sandbox 1  ]                                      running  │
│   [ sandbox 2  ]                                      stopped  │
│   [+ New sandbox ]                                             │
│                                                                │
│   Enter to start  s for settings  x to stop  Del to unregister │
│                                                                │
│   , for sbx tool-wide settings                                 │
└────────────────────────────────────────────────────────────────┘
```

No sandboxes:

```
┌────────────────────────────────────────────────────────────────┐
│  SBX                                                           │
│                                                                │
│  Existing sandboxes                                            │
│                                                                │
│   [no sandboxes]                                               │
│   [+ New sandbox ]                                             │
│                                                                │
│   , for sbx tool-wide settings                                 │
└────────────────────────────────────────────────────────────────┘
```



## New sandbox
Logic:
  1) pick a folder
  2) provide config.json
    1) has no .sandbox/config.json
      -> would you like to initialize a new sandbox config
         or provide a custom path for the config.json
       Initialize


    2) has .sandbox/config.json
      - use this one or choose a different path?

  3) provide sandbox name
     prefilled default - same logic as in CLI

After register: go to the main screen with the new sandbox selected.

### 1. Pick folder

- Folder input: plain text field, prefilled with the current working directory.
- Refuse to continue on a folder that doesn't exist — show `! Folder not found`.

```
┌────────────────────────────────────────────────────────────────┐
│  New sandbox — Project folder                              1/3 │
│                                                                │
│  Folder  [C:\code\my-project_____________________________]     │
│                                                                │
│  Enter to continue  Esc to go back                             │
└────────────────────────────────────────────────────────────────┘
```

Folder already has a sandbox:

```
┌────────────────────────────────────────────────────────────────┐
│  New sandbox — Project folder                              1/3 │
│                                                                │
│  Folder  [C:\code\my-project_____________________________]     │
│                                                                │
│  ! This folder already has a sandbox: my-project               │
│                                                                │
│  Enter to continue  Esc to go back                             │
└────────────────────────────────────────────────────────────────┘
```
Enter to continue should be disabled (grey) here

### 2a. Config — folder has no .sandbox/config.json

Initialize writes `.sandbox/config.json` (CLI `init` defaults) only once register succeeds — Esc or a failed register leaves nothing behind.

```
┌────────────────────────────────────────────────────────────────┐
│  New sandbox — Provide config                              2/3 │
│                                                                │
│  No .sandbox/config.json in C:\code\my-project                 │
│                                                                │
│   [ Initialize a new config ]                                  │
│   [ Use a config from another path ]                           │
│                                                                │
│  Enter to choose  Esc to go back                               │
└────────────────────────────────────────────────────────────────┘
```

### 2b. Config — folder has .sandbox/config.json

```
┌────────────────────────────────────────────────────────────────┐
│  New sandbox — Provide config                              2/3 │
│                                                                │
│  Found C:\code\my-project\.sandbox\config.json                 │
│                                                                │
│   [ Use this one ]                                             │
│   [ Choose a different path ]                                  │
│                                                                │
│  Enter to choose  Esc to go back                               │
└────────────────────────────────────────────────────────────────┘
```

### 2c. Config — custom path

```
┌────────────────────────────────────────────────────────────────┐
│  New sandbox — Provide config                              2/3 │
│                                                                │
│  Config  [C:\configs\my-project.json_____________________]     │
│                                                                │
│  Enter to continue  Esc to go back                             │
└────────────────────────────────────────────────────────────────┘
```

### 3. Name

- Enter refuses a name that breaks the sandbox-name rules (main spec, Sandbox names) and shows the broken rule in the warning line, e.g. `! Name too long — at most 16 characters (use a shorter name)`. The folder-name prefill is checked the same way when Enter is pressed.

```
┌────────────────────────────────────────────────────────────────┐
│  New sandbox — Name                                        3/3 │
│                                                                │
│  Name  [my-project_______________________________________]     │
│                                                                │
│  Folder  C:\code\my-project                                    │
│  Config  C:\code\my-project\.sandbox\config.json               │
│                                                                │
│  Enter to register   Esc to go back                            │
└────────────────────────────────────────────────────────────────┘
```

Name taken:

```
┌────────────────────────────────────────────────────────────────┐
│  New sandbox — Name                                        3/3 │
│                                                                │
│  Name  [my-project_______________________________________]     │
│                                                                │
│  ! A sandbox named my-project already exists                   │
│                                                                │
│  Enter to register   Esc to go back                            │
└────────────────────────────────────────────────────────────────┘
```


## Sandbox settings

Registered settings:
  - name [unchangeable for now]
  - project folder [unchangeable for now]
  - config path [unchangeable for now]
Config.json contents:
  - these should refresh in case config path changes
  - shell, mounts, networking

Once something is changed in the config,
the line should say `Config [modified]`.

Ctrl+S saves it ([modified] goes away). Save rewrites the JSON with 2-space indent and keeps keys the TUI doesn't know.

- Shell: ←/→ cycles every shell kind; show each as its config value and full name (table in `specs/spec.md`, Shell), e.g. `pwsh — PowerShell 7+`; mark ones not found on this machine `(not found)`.
- Network: ←/→ cycles the presets.
- Mounts: add and remove only, no in-place edit. On add, refuse a source that doesn't exist or a target that is absolute or contains `..` — show the reason in the Add mount dialog.
If user tries to go back when modified, show the unsaved-changes confirm dialog (see Confirm dialog).

```
┌────────────────────────────────────────────────────────────────┐
│  Sandbox settings — my-project                         running │
│                                                                │
│  Registration                                                  │
│    Name     my-project                                         │
│    Folder   C:\code\my-project                                 │
│    Config   C:\code\my-project\.sandbox\config.json            │
│                                                                │
│  Config                                                        │
│    Shell    < git-bash — Git Bash >                            │
│    Network  < claude-api-only >                                │
│    Mounts                                                      │
│      source                        target                      │
│      .                             repo                        │
│      ~/.config/some-tool.json      config/some-tool.json       │
│      [+ Add mount ]                                            │
│                                                                │
│  ! Mount changes apply once all sessions end                   │
│                                                                │
│  ←/→ change  a add mount  Del remove mount                     │
│  Ctrl+S save  Esc to go back                                   │
└────────────────────────────────────────────────────────────────┘
```

Add mount (a, or Enter on "+ Add mount"):

```
┌────────────────────────────────────────────────────────────────┐
│  Add mount                                                     │
│                                                                │
│  Source  [C:\Users\me\.gitconfig____________________]          │
│  Target  [config/.gitconfig_________________________]          │
│                                                                │
│  Enter to add  Esc to cancel                                   │
└────────────────────────────────────────────────────────────────┘
```

Config file missing or invalid — config section hidden until the file is restored or fixed. Invalid JSON shows `! Config invalid: <parse error>` in the same place:

```
┌────────────────────────────────────────────────────────────────┐
│  Sandbox settings — my-project                         stopped │
│                                                                │
│  Registration                                                  │
│    Name     my-project                                         │
│    Folder   C:\code\my-project                                 │
│    Config   C:\configs\missing.json                            │
│                                                                │
│  ! Config not found: C:\configs\missing.json                   │
│                                                                │
│  Esc to go back                                                │
└────────────────────────────────────────────────────────────────┘
```



## SBX tool-wide settings

```
┌──────────────────────────────┐
│  Settings                    │
│                              │
│   [ Uninstall ]              │
│                              │
│  Esc to go back              │
└──────────────────────────────┘
```

## Confirm dialog

Role: one modal yes/no dialog, shared by every confirmation so they all look and behave the same.

- Build: a Textual `ModalScreen` — Textual ships no ready-made confirm widget; the screen dims what's underneath and its bindings take precedence over the app's.
- Layout: centred box, title, one- or two-line message, buttons in a row, key hints.
- Keys: ←/→ or Tab move between buttons, Enter presses the focused one, Esc = Cancel.
- Focus: Cancel on open — a stray Enter never destroys anything.
- Result: returns the pressed button to the caller; nothing happens until then.

```
┌──────────────────────────────────────────────────┐
│  Unregister my-project?                          │
│                                                  │
│  Removes the sandbox's mounts and ACLs.          │
│  Project files are not touched.                  │
│                                                  │
│   [ Cancel ]   [ Unregister (asks for admin) ]   │
│                                                  │
│  Enter to choose  Esc to cancel                  │
└──────────────────────────────────────────────────┘
```

Uses:

| trigger | title | message | buttons (Cancel focused first) |
|---|---|---|---|
| Del on a stopped sandbox | Unregister `<name>`? | Removes the sandbox's mounts and ACLs. Project files are not touched. | Cancel, Unregister (asks for admin) |
| Del on a running sandbox | Unregister `<name>`? | Ends its N running sessions, then removes its mounts and ACLs. | Cancel, Unregister (asks for admin) |
| Uninstall | Uninstall sbx? | Unregisters all N sandboxes and removes the sandbox user. Project files are not touched. | Cancel, Uninstall (asks for admin) |
| Esc or Ctrl+C in sandbox settings with unsaved changes | Unsaved changes | Save changes to `<config path>`? | Cancel, Discard, Save |

- After uninstall: go to the Welcome screen.
- After unregister: stay on the main screen, focus the next sandbox in the list.

# Testing

- Flows: Pilot tests against a fake engine — every key binding, screen transition, dialog and engine call above.
- Layout: one `pytest-textual-snapshot` baseline per screen and dialog state, at 80×24. Baselines are generated during implementation and reviewed afterwards.
- Real machine: a scripted system test drives the installed TUI through install, register, start, stop, unregister and uninstall, with real UAC prompts.

# Follow-ups

- Folder/file path autocomplete in path inputs (project folder, config path, mount source) — similar to Claude Code's path completion.

