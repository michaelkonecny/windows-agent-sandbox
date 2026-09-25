# The logo
```
            ██
            ██
  ██████    ███████     ██         ██
 ███        ███   ███     ███    ███
  ██████    ███   ███       █████
      ███   ███   ███     ███   ███      █  
 ███████    ███████   ████        ███████
```

The above logo should appear on the top on all screens. It's very nice.

# Behaviour

- Launch: `sbx` with no arguments opens the TUI.
- Start (Enter on a sandbox): the TUI suspends and hands the terminal to the sandboxed shell, exactly as `sbx start` does. When the shell exits, the TUI resumes on the main screen.
- Admin prompts (install, uninstall, create, destroy, start with mount repair):
  - Label each such action "(asks for admin)". Start only knows once its check has run — show "Repairing mounts — asks for admin" then.
  - Show a "Waiting for admin approval…" overlay while the UAC prompt is open; keep the screen responsive.
  - On decline, stay on the same screen with "Cancelled — needs admin approval". Nothing changed; pressing the action again retries.
  - Wait indefinitely on an unanswered prompt — the TUI can't cancel UAC.
- Start errors:
  - Run all start checks (and any mount repair) before handing over the terminal.
  - Show a refusal (not installed, missing mount source, shell not found) as a modal dialog with a one-line message; Enter or Esc dismisses.
  - Show a runner failure, after the TUI resumes, in the same dialog plus `[ View log ]` — opens the tail of `C:\Users\Public\sbx-runner.log` in a scrollable view.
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

## Main screen 

```
┌────────────────────────────────────────────────────────────────┐
│  SBX                                                           │
│                                                                │
│  Existing sandboxes                                            │
│                                                                │
│   [ sandbox 1  ]                                               │
│   [ sandbox 2  ]                                               │
│   [+ New sandbox ]                                             │
│                                                                │
│   Enter to start  s for settings  Del to destroy               │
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

### 1. Pick folder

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

### 2a. Config — folder has no .sandbox/config.json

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

```
┌────────────────────────────────────────────────────────────────┐
│  New sandbox — Name                                        3/3 │
│                                                                │
│  Name  [my-project_______________________________________]     │
│                                                                │
│  Folder  C:\code\my-project                                    │
│  Config  C:\code\my-project\.sandbox\config.json               │
│                                                                │
│  Enter to create   Esc to go back                              │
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
│  Enter to create   Esc to go back              │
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

Ctrl+S saves it ([modified] goes away).
If user tries to go back when modified, he should get an 'are you sure' prompt as in any std editor.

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
│    Shell    < git-bash >                                       │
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

Config file missing or invalid — config section hidden until the file is restored or fixed:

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

