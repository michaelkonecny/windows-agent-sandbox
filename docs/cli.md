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

A sandbox is a project folder plus its config file — never a name.

- `[path]` — the project folder. Default: the current folder.
- `--config <file>` — the config file. Default: `<path>\.sandbox\config.json`.

The same folder with another `--config` is another sandbox. Moving or renaming the project folder makes a new sandbox on its next start; the old one shows `folder missing` until you `sbx rm` it.

## Sandbox name

Role: what the TUI, the shell prompt and Claude Code's status line call a sandbox. Display only — commands never take it.

- The project folder's name: `app`.
- The full path instead, when another sandbox's folder has the same name: `C:\code\app`.
- Plus the config file's name, when several sandboxes share the folder: `app (ci.json)`.

A session keeps the name it started with; adding or removing other sandboxes changes it from the next start.

## Common options

- `--verbose`, `-v` — also print the log to stderr. Every command logs to `%LOCALAPPDATA%\sbx\logs\sbx.log`.

Errors are one line starting `error:`, with exit code 1.

## `sbx install`

Function: one-time setup — prepares sbx's copy of Git and checks this machine.

- Needs no admin rights.
- Refuses an unsupported Windows build, naming the requirement.
- Warns about shells it can't find (`warning: ...`); you can still use the others.
- Prints `sbx installed.`

## `sbx init [path]`

Function: create a default `.sandbox\config.json` in `path`.

- Default config: project folder mounted `rw`, shell `git-bash`, network `none` (see [configuration](configuration.md)).
- Refuses when the file already exists.
- Prints `config created: <path>`.

## `sbx start [path] [--config file]`

Function: open a session — a sandboxed shell in your terminal — creating the sandbox on its first start.

Before launching, checks:
- `sbx install` has run, and the platform is supported.
- The config file exists and parses — no config points you to `sbx init`.
- Every mount source and every `environment` source exists.
- The shell is found and readable in the sandbox.

Any failure is a one-line error; nothing starts.

In the session:
- The shell runs in your terminal like it would outside: colours, Tab completion, history, full-screen programs (editors, Claude Code), window resizing.
- Ctrl+C goes to the sandboxed program, not to sbx.
- The shell starts in the project folder.
- The prompt starts with `(sbx:<sandbox name>) `, so you can tell a sandboxed shell from a host one. A `PROMPT_COMMAND` set in your bash startup files, or a PowerShell `prompt` function defined after your profile loads, replaces the tag.
- Exiting the shell ends the session; `sbx start` returns the shell's exit code.
- Closing the terminal window ends the session and everything running in it, background jobs included.

Notes:
- On a running sandbox, prints `sandbox already running. starting another session..` and opens another session. Sessions are independent; exiting one leaves the others running. They share files (mounts, profile), not processes.
- Each session reads the config as it is at its own start.
- With piped or redirected input (`echo ls | sbx start`), the input goes to the shell and `sbx start` exits with the shell's exit code — usable in scripts.

## `sbx stop [path] [--config file]`

Function: end every session of the sandbox.

- Prints `sandbox stopped (<n> sessions).` or `sandbox not running.`

## `sbx status [path] [--config file]`

Function: show one sandbox's details.

- Shows folder, config, state, profile folder and size, last start.
- Per running session: the `sbx start` process ID, the container's process ID, the proxy port (`-` without a proxy).
- A sandbox never started shows `state: never started`.

## `sbx list`

Function: list every sandbox sbx knows.

- One line per sandbox: folder, config (when not the default), state, last start.
- States: `running (<n> sessions)`, `stopped`, `folder missing`.
- Also lists orphaned profiles — profile folders no sandbox refers to — with their size. `sbx rm --all` removes them.

## `sbx rm [path] [--config file]`

Function: remove a sandbox — stop its sessions, delete its sandbox profile and forget it.

- Deletes everything made inside the sandbox's profile, logins included. Never touches the project folder, its files or the config.
- Prints what it deleted and the profile's size.
- Works when the project folder no longer exists.
- Linked logins (`target: "@profile/..."`) are unlinked; your host files stay.
- A locked file in the profile → error, exit 1, the sandbox stays listed. Close whatever holds the file and run `sbx rm` again.

## `sbx rm --all`

Function: remove every sandbox, orphaned profiles included.

- Same as `sbx rm` for each one.

## `sbx uninstall`

Function: remove everything sbx created on this machine.

- Removes every sandbox (as `sbx rm --all`) and sbx's data folder, `%LOCALAPPDATA%\sbx`.
- Prints the install folder; delete it yourself to finish.
- Project folders and configs are not touched.
