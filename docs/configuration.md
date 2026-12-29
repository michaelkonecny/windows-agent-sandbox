# Configuration

Each sandbox is configured by one JSON file: `.sbx/config.json` in the project folder, or any file you pass as `--config <file>`. `sbx init` creates the default one:

```json
{
  "mounts": [
    { "source": ".", "mode": "rw" }
  ],
  "shell": "git-bash",
  "network": "none"
}
```

That gives you the project folder read-write, a Git Bash shell, and no network.

- sbx reads the file at every `sbx start`. Changes apply to sessions started afterwards; running sessions keep what they started with.
- Inside the sandbox, `<project>\.sbx\` is read-only — an agent can't change its own config.
- Unknown keys are ignored.

## A fuller example

```json
{
  "mounts": [
    { "source": ".", "mode": "rw" },
    { "source": "~/AppData/Local/Programs/Python/Python314", "mode": "ro" },
    { "source": "~/.ssh", "target": "@profile/.ssh", "mode": "ro" }
  ],
  "shell": "git-bash",
  "network": "claude-api-only",
  "environment": {
    "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
    "CLAUDE_CODE_OAUTH_TOKEN": { "file": "~/.sbx/claude-token" },
    "GH_TOKEN": { "env": "GH_TOKEN" }
  },
  "command": "claude"
}
```

## Paths

Every path in the config may use:

| path form | means |
| --- | --- |
| `.` | the project folder — the folder given to `sbx start`, even when `--config` points elsewhere |
| `~` or `~/...` | your Windows user profile (`C:\Users\<you>`) |
| relative, e.g. `tools/bin` | under the project folder |
| absolute, e.g. `D:/data` | as is |

Use forward slashes; backslashes work too but must be doubled in JSON (`"D:\\data"`).

### Sandbox folders

Mount targets and `environment` values may name a folder inside the sandbox:

| path form | means |
| --- | --- |
| `@profile/...` | in the sandbox profile — the sandbox's home folder, shared by all its sessions and kept between them (see What else the sandbox gets) |
| `@session/...` | in the session folder — a folder in the sandbox profile that belongs to one session and is deleted when that session ends |

Use `@session` for state sessions must not share, e.g. a separate Claude Code config per session: `"CLAUDE_CONFIG_DIR": "@session/claude"`.

## `mounts`

Role: the host files and folders the sandbox may use, beyond its defaults.

- `source` — host file or folder. Required. The sandbox sees it at the same path as the host.
- `mode` — `ro` (read-only) or `rw` (read-write). Default `ro`.
- `target` — optional, only `@profile/<path>` or `@session/<path>` (see Sandbox folders): also make the source appear at that path. `@profile` for logins and settings tools look for in your home folder, e.g. `~/.ssh`; `@session` for files one session's own folder needs, e.g. `@session/claude/settings.json`.

Notes:
- Every source must exist, or `sbx start` refuses, naming the mount.
- Mount the project folder (`.`) yourself — `sbx init` does; without it the sandbox can't see your project.
- Duplicate sources or targets, and targets containing `..`, are rejected.
- A `target` not starting with `@profile/` or `@session/` is ignored with a warning; the mount still works at its real path.
- A `@session` target is linked anew in each session's folder. Ending the session removes the link, never your host file or folder.
- A file `target` is a hardlink (a second name for the same file). It works only when the file is on the same drive as the sandbox profile (`%LOCALAPPDATA%`). A tool that saves by writing a new file and renaming it over the old one breaks the link: the sandbox gets its own copy, your host file stays unchanged. Claude Code saves this way — give its login as an env var instead (see [credentials](credentials.md)).
- A tool installed in your profile (e.g. per-user Python) needs a `ro` mount of its folder to run in the sandbox. Tools under `C:\Program Files` work without one.

## `shell`

Goal: pick the shell each session runs. Default `git-bash`.

| `shell` value | shell | notes |
| --- | --- | --- |
| `git-bash` | Git Bash | the copy of Git for Windows that ships with sbx; login shell |
| `cmd` | Command Prompt | |
| `powershell` | Windows PowerShell 5.1 | its web cmdlets need `-Proxy $env:HTTPS_PROXY` under `claude-api-only` |
| `pwsh` | PowerShell 7+ | the MSI install; a per-user install also needs a `ro` mount of its folder. The Microsoft Store build can't run in a sandbox |

Every shell gets sbx's own `git` first on `PATH` — a host Git for Windows can't run inside a sandbox.

sbx's one-time setup warns about shells it can't find (in the TUI); `sbx start` refuses a shell that isn't found or isn't readable in the sandbox.

## `network`

Goal: pick what the sandbox may reach over the network. Default `none`.

| `network` value | sandbox may reach |
| --- | --- |
| `none` | nothing — no TCP or UDP, IPv4 or IPv6 |
| `claude-api-only` | HTTPS to the Anthropic API and Claude login domains, plus plain-HTTP certificate checks for them. Enough to run Claude Code |
| `all` | anything |

Notes:
- `claude-api-only` works through a proxy sbx runs per session; the session gets `HTTP_PROXY` / `HTTPS_PROXY` set. A tool that ignores them is blocked, not let through.
- Under `claude-api-only`, processes in the sandbox can't reach each other over loopback (`localhost`) — local dev servers, `dotnet test` and Playwright fail. Use `all` for those, or run them outside the sandbox.
- `ping` never works in a sandbox.
- Custom allowlists aren't supported yet.

Details: [security](security.md).

## `environment`

Role: env vars set in every session.

Each value is one of:
- a string — set as is: `"DOTNET_CLI_TELEMETRY_OPTOUT": "1"`. A string that starts with `@profile/` or `@session/` (or is just `@profile` or `@session`) becomes the full Windows path of that sandbox folder: `"CLAUDE_CONFIG_DIR": "@session/claude"` → `...\s\<session id>\claude` in the profile.
- `{ "file": "<path>" }` — the content of a host file, trimmed. The file itself is never visible in the sandbox.
- `{ "env": "<NAME>" }` — a host env var, read from the environment of `sbx start`.

Notes:
- Read at every start. A missing or empty source makes `sbx start` refuse, naming the variable.
- Never put a token in as a string — the config file is readable inside the sandbox, and often committed. Use `file` or `env`.
- A sandbox-folder string may not contain `..` or `;` — sbx doesn't split lists. sbx creates only the session folder itself; the tool creates its own folder under it.
- A literal value starting with `@profile/` or `@session/` can't be set.

## `command`

Role: a command each session runs right after its shell starts, e.g. `claude`. Default: none.

- Write it in the shell's own language (cmd, bash or PowerShell). It runs as if you typed it at the first prompt — after the shell's startup files, with your aliases and functions.
- When it exits you're at the shell's prompt; type `exit` to leave the sandbox. Ctrl+C stops it like any command.
- Runs only in an interactive session. `sbx start` with piped input (a script) doesn't run it.
- Runs once per session — a shell you start inside the session doesn't run it again.
- Empty or only spaces → no command. Not a string → `sbx start` refuses.
- Your user setting `command` replaces it (see User settings).

Notes:
- Under cmd, a `claude` launch command runs without the sandbox's status line tag — the tag comes from a `doskey` macro, and those apply only to typed commands. git-bash, powershell and pwsh have no such gap.
- git-bash: a `PROMPT_COMMAND` set in your bash startup files inside the sandbox replaces sbx's, and the command doesn't run (nor does the prompt tag show).

## `workarounds`

Role: opt-in fixes for tools that break in a sandbox because of gaps in Windows' app sandboxing. Default: none.

```json
{
  "workarounds": ["wait-named-pipe", "claude-voice"]
}
```

Experimental: each one is temporary and goes away once Windows, or the tool, fixes the gap. Turn on only the ones your tools need.

| workaround | purpose |
| --- | --- |
| `wait-named-pipe` | Without it: .NET tools whose processes talk over named pipes hang or fail with "unable to connect to it's pipe" — `msbuild /m`, Visual Studio's MSBuild nodes, and Roslyn-based tools (analyzers, refactoring and code-metrics tools, anything that opens a `.sln` or `.csproj` with Roslyn). Waiting for a pipe looks outside the sandbox, and a pipe open only to your user denies the sandbox's other processes.<br>With it: pipe waits find the sandbox's own pipes, and such pipes also admit processes of the same sandbox — never other sandboxes. Doesn't reach .NET programs compiled ahead of time (NativeAOT): they load no profiler. |
| `find-named-pipe` | Without it: Visual Studio's ServiceHub services time out, and the packages that need them fail to load — a search for a pipe by name doesn't find pipes created inside the sandbox.<br>With it: such a search also looks among the sandbox's own pipes and returns them under their usual names. |
| `vs-common-registry` | Without it: Visual Studio's sign-in packages fail to load — the sandbox can't read the registry key with your Visual Studio account state (`HKCU\Software\Microsoft\VSCommon`).<br>With it: the denied key reads as absent, so the packages load, signed out of your account. Grants no access to the key. |
| `vs-unicode-output` | Without it: in Visual Studio C++ builds, `link.exe` crashes (`MSB6006`) when an incremental link falls back to a full link — the restarted linker inherits an output handle that's no longer valid, and the sandbox turns its use into a crash.<br>With it: tools get no `VS_UNICODE_OUTPUT`, so they write to standard output, which MSBuild captures. |
| `intel-z7` | Without it: Debug builds with Intel Fortran (`ifort`) and Intel C++ Classic (`icl`) lose their debug info (`error code 23 ... opening pdb` per file) and recompile every file on every build — the compilers can't reach the PDB server inside the sandbox.<br>With it: debug info goes into each object file (`/Z7`), which needs no PDB server. sbx sets `__INTEL_POST_FFLAGS` and `__INTEL_POST_CFLAGS` to `/Z7`, appending it to a value your `environment` gives them, and `ForceImportAfterCppTargets`, which your `environment` then can't set. The first build after switching between host and sandbox recompiles, since the compiler options differ. |
| `claude-voice` | Without it: `/voice` crashes Claude Code as soon as recording starts — its audio module passes an invalid handle, which the sandbox turns into a crash where Windows otherwise just returns an error.<br>With it: that call returns the same error as outside the sandbox, and recording goes on. Covers the native `claude.exe` typed by name in the session's shell; not yet in cmd sessions. |

Notes:
- All but `intel-z7` work by loading a helper DLL into processes — as the profiler of .NET processes, or into `claude.exe` for `claude-voice`. While one is on, your `environment` can't set the variables sbx sets for it: `COR_ENABLE_PROFILING`, `COR_PROFILER*`, `SBX_WORKAROUND_HOOKS`, also `CORECLR_ENABLE_PROFILING`, `CORECLR_PROFILER*` with `wait-named-pipe`, and `SBX_CLAUDE_LAUNCHER` with `claude-voice`. `sbx start` refuses, naming the variable. So a .NET profiler of your own (code coverage, tracing) can't be combined with them.

## User settings

Role: your own settings for every sandbox on this machine — one file, `settings.json` in sbx's data folder (`%LOCALAPPDATA%\sbx-data\settings.json`, see [CLI](cli.md), Data folder).

```json
{
  "command": "claude"
}
```

- `command` — launch command for every session. When set and not empty, it replaces the config's `command`; otherwise the config's applies. It can't switch a config's command off.
- Edit it by hand, or in the [TUI](tui.md)'s sbx settings.
- Read at every `sbx start`. A file that isn't valid JSON makes `sbx start` refuse: `error: settings file <path>: <reason>`.
- Never visible inside a sandbox. Uninstalling sbx deletes it.

## What else the sandbox gets

Every session also gets, without any config:
- Its sandbox profile, read-write — a folder sbx creates per sandbox, used as the sandbox's home folder (`USERPROFILE`, `HOME`, `APPDATA`, `LOCALAPPDATA`, `TEMP`). Tool settings, logins made inside the sandbox, `git config --global` and package caches land here. It persists across sessions, isn't shared with other sandboxes, and `sbx rm` deletes it.
- Its session folder, read-write — `s\<session id>\` in the profile, what `@session` names. Deleted when the session ends; one left behind by a killed `sbx start` goes at the sandbox's next start.
- Read-only `C:\Windows`, `C:\Program Files`, `C:\Program Files (x86)` and sbx's install folder.
- Your user and system env vars as a fresh Windows logon would get them — not variables set only in the terminal you ran `sbx start` from.
- For Claude Code: `CLAUDE_CONFIG_DIR` (inside the profile; your `environment` can set another, e.g. `@session/claude`), `CLAUDE_CODE_GIT_BASH_PATH`, and `SBX_CLAUDE_SETTINGS` — the file `claude` gets with `--settings` (see [credentials](credentials.md)).
- A `claude` command that adds `--settings "$SBX_CLAUDE_SETTINGS"` to Claude Code's arguments, for the sandbox's status line: a script first on `PATH` in git-bash, a function in powershell and pwsh, a `doskey` macro in cmd.
- `SBX_SANDBOX` — the sandbox name (as the [TUI](tui.md) shows it), for scripts and custom prompts (starship, oh-my-posh).
- A prompt starting with `(sbx:<sandbox name>) ` in every shell.

## Several configs for one folder

One folder with two config files (`--config a.json`, `--config b.json`) is two sandboxes, each with its own profile. Pass the same `--config` to every command for that sandbox.
