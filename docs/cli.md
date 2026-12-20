# CLI

```
sbx init [path]                      create .sbx/config.json
sbx start [path] [--config file]     open a session; creates the sandbox on its first start
sbx stop [path] [--config file]      end every session of the sandbox
sbx status [path] [--config file]    sandbox details and its sessions
sbx list                             every sandbox with its state
sbx rm [path] [--config file]        remove the sandbox
sbx rm --all                         remove every sandbox
sbx update                           install the newest release
```

`sbx` with no arguments opens the [TUI](tui.md). `sbx <command> --help` shows a command's options. `sbx --version` prints the version.

## Addressing a sandbox

A sandbox is defined by a project folder plus its config file.

- `[path]` — the project folder. Default: the current folder.
- `--config <file>` — the config file. Default: `<path>\.sbx\config.json`.

The same folder with another `--config` is another sandbox. Moving or renaming the project folder makes a new sandbox on its next start; the old one shows `folder missing` until you `sbx rm` it.

## Common options

- `--verbose`, `-v` — also print the log to stderr. Every command logs to `logs\sbx.log` in sbx's data folder.

Errors are one line starting `error:`, with exit code 1.

## Data folder

sbx keeps its sandboxes, their profiles, session records, logs and your user settings (`settings.json`, see [configuration](configuration.md), User settings) in its data folder, `%LOCALAPPDATA%\sbx-data`. Set `SBX_DATA` to a full path to use another folder, e.g. to try things without touching your sandboxes. Keep it short: sandbox profiles nest under it, and some build tools fail on long paths.

## `sbx init [path]`

Creates a default `.sbx\config.json` in `path`.

- Default config: project folder mounted `rw`, shell `git-bash`, network `none` (see [configuration](configuration.md)).
- Refuses when the file already exists.

## `sbx start [path] [--config file]`

Opens a session — a sandboxed shell in your terminal — creating the sandbox on its first start.

You can tell you're in the sandbox when the prompt begins with `(sbx:<sandbox name>)`.

- Runs the launch command first, when the config or your user settings give one — only when you start it from a terminal, not with piped input (see [configuration](configuration.md), `command`).
- Refuses, before starting anything, when your user settings file isn't valid: `error: settings file <path>: <reason>`.

Exit the sandbox by typing `exit`.

## `sbx stop [path] [--config file]`

Ends every session of the sandbox.

## `sbx status [path] [--config file]`

Shows one sandbox's details: folder, config, state, profile folder and size, last start.

## `sbx list`

Lists every sandbox sbx knows.

## `sbx rm [path] [--config file]`

Removes a sandbox — stops its sessions, deletes its sandbox profile and forgets it.

- Deletes everything made inside the sandbox's profile, logins included. Never touches the project folder, its files or the config.

## `sbx rm --all`

Removes every sandbox, orphaned profiles included.

- Same as `sbx rm` for each one.

## `sbx update`

Installs the newest release of sbx.

- Refuses while any session runs — end them first (`sbx stop`, or exit the shells).
- Downloads the whole new version (about 240 MB), showing progress; it's in place a few seconds after the command ends.
- Works only for sbx installed by Setup.

## Update notice

`sbx start`, `sbx list`, `sbx status` and the TUI print a line when a newer release is out, e.g. `sbx 0.1.4 is available (you have 0.1.3) - run 'sbx update'`. They check GitHub in the background at most once a day and never wait for it. Set `SBX_NO_UPDATE_CHECK=1` to turn the check off.
