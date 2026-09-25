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
│   Ctrl+, for sbx tool-wide settings                            │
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
│  New sandbox — 1/3 Project folder                              │
│                                                                │
│  Folder  [C:\code\my-project_____________________________]     │
│                                                                │
│  Enter to continue  Esc to go back                             │
└────────────────────────────────────────────────────────────────┘
```

Folder already has a sandbox:

```
┌────────────────────────────────────────────────────────────────┐
│  New sandbox — 1/3 Project folder                              │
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
│  New sandbox — 2/3 Config                                      │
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
│  New sandbox — 2/3 Config                                      │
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
│  New sandbox — 2/3 Config                                      │
│                                                                │
│  Config  [C:\configs\my-project.json_____________________]     │
│                                                                │
│  Enter to continue  Esc to go back                             │
└────────────────────────────────────────────────────────────────┘
```

### 3. Name

```
┌────────────────────────────────────────────────────────────────┐
│  New sandbox — 3/3 Name                                        │
│                                                                │
│  Name  [my-project_______________________________________]     │
│                                                                │
│  Folder  C:\code\my-project                                    │
│  Config  C:\code\my-project\.sandbox\config.json               │
│                                                                │
│  Enter to create (asks for admin)  Esc to go back              │
└────────────────────────────────────────────────────────────────┘
```

Name taken:

```
┌────────────────────────────────────────────────────────────────┐
│  New sandbox — 3/3 Name                                        │
│                                                                │
│  Name  [my-project_______________________________________]     │
│                                                                │
│  ! A sandbox named my-project already exists                   │
│                                                                │
│  Enter to create (asks for admin)  Esc to go back              │
└────────────────────────────────────────────────────────────────┘
```




## Register sandbox

```
┌──────────────────────────────┐
│  Register sandbox            │
│                              │
│  Dir path  [____________]    │
│  alias     [____________]    │
│  config path [default]       │
│                              │
│  Esc to go back              │
└──────────────────────────────┘
```

alias should be pre-filled from dir name
  - It should mirror the logic used in the CLI.
    Actually, the logic should live in only one place and be reused in the CLI and here.

## Sandbox settings

```
┌──────────────────────────────┐
│  Sandbox edit                │
│                              │
│  Shell                       │
│  Mounts                      │
│                              │
│  Networking                  │
│                              │
└──────────────────────────────┘
```

## Settings

```
┌──────────────────────────────┐
│  Settings                    │
│                              │
│   [ Uninstall ]              │
│                              │
│  Esc to go back              │
└──────────────────────────────┘
```

