# CLI

```
sbx install                          one-time setup
sbx init [path]                      create .sandbox/config.json
sbx start [path] [--config file]     open a session; creates the sandbox on its first start
sbx stop [path] [--config file]      end every session of the sandbox
sbx status [path] [--config file]    sandbox details and its sessions
sbx list                             every sandbox with its state
sbx rm [path] [--config file]        remove the sandbox
sbx rm --all                         remove every sandbox
sbx uninstall                        remove every sandbox and sbx's data
```

`sbx` with no arguments opens the [TUI](tui.md). `sbx <command> --help` shows a command's options.

## Addressing a sandbox

A sandbox is defined by a project folder plus its config file.

- `[path]` — the project folder. Default: the current folder.
- `--config <file>` — the config file. Default: `<path>\.sandbox\config.json`.

The same folder with another `--config` is another sandbox. Moving or renaming the project folder makes a new sandbox on its next start; the old one shows `folder missing` until you `sbx rm` it.

## Common options

- `--verbose`, `-v` — also print the log to stderr. Every command logs to `%LOCALAPPDATA%\sbx\logs\sbx.log`.

Errors are one line starting `error:`, with exit code 1.

## `sbx install`

One-time setup — prepares sbx's copy of Git and checks this machine.

- Needs no admin rights.
- Refuses an unsupported Windows build, naming the requirement.
- Warns about shells it can't find (`warning: ...`); you can still use the others.

## `sbx init [path]`

Creates a default `.sandbox\config.json` in `path`.

- Default config: project folder mounted `rw`, shell `git-bash`, network `none` (see [configuration](configuration.md)).
- Refuses when the file already exists.

## `sbx start [path] [--config file]`

Opens a session — a sandboxed shell in your terminal — creating the sandbox on its first start.

You can tell you're in the sandbox when the prompt begins with `(sbx:<sandbox name>)`.

Exit the sandbox by typing `exit`.

## `sbx stop [path] [--config file]`

Ends every session of the sandbox.

## `sbx status [path] [--config file]`

Shows one sandbox's details: folder, config, state, profile folder and size, last start.

- Per running session: the `sbx start` process ID, the container's process ID, the proxy port (`-` without a proxy).
- A sandbox never started shows `state: never started`.

## `sbx list`

Lists every sandbox sbx knows.

- One line per sandbox: folder, config (when not the default), state, last start.
- States: `running (<n> sessions)`, `stopped`, `folder missing`.
- Also lists orphaned profiles — profile folders no sandbox refers to — with their size. `sbx rm --all` removes them.

## `sbx rm [path] [--config file]`

Removes a sandbox — stops its sessions, deletes its sandbox profile and forgets it.

- Deletes everything made inside the sandbox's profile, logins included. Never touches the project folder, its files or the config.
- Works when the project folder no longer exists.
- Linked logins (`target: "@profile/..."`) are unlinked; your host files stay.
- A locked file in the profile → error, exit 1, the sandbox stays listed. Close whatever holds the file and run `sbx rm` again.

## `sbx rm --all`

Removes every sandbox, orphaned profiles included.

- Same as `sbx rm` for each one.

## `sbx uninstall`

Removes everything sbx created on this machine.

- Removes every sandbox (as `sbx rm --all`) and sbx's data folder, `%LOCALAPPDATA%\sbx`.
- Leaves the install folder; delete it yourself to finish.
- Project folders and configs are not touched.
