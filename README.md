# sbx - a sandbox for coding agents on Windows

Run coding agents such as Claude Code safely on Windows: each sandbox sees only the folders you give it, reaches only the network you allow, and keeps its own logins and settings. The aim is to reduce the risk of damage to your machine and of leaking intellectual property.

Inspired by devcontainers: a sandbox is a project folder plus a small JSON config next to it.

No admin rights needed — not to install, not to run.

## Requirements

Windows 11 (not Windows Server) with MXC's process isolation, at or above these builds ([source](https://github.com/microsoft/mxc/blob/main/docs/backends/process-container/os-version-support.md), checked 2026-12-07):

| Windows 11 release | minimum build (build.UBR) | update that brings it |
| --- | --- | --- |
| 24H2 | 26100.9278 | KB5120998 (August 2026) |
| 25H2 | 26200.9278 | KB5120998 (August 2026) |
| 26H2 | 26300.9550 | KB5124010 (September 2026) |
| 26H1 | 28000.2804 | KB5120996 (August 2026) |

`sbx install` and `sbx start` refuse unsupported machines, naming what's missing.

## Install

1. Unzip `sbx-<version>.zip` anywhere, e.g. `%LOCALAPPDATA%\Programs\sbx`.
2. Add that folder to your user `PATH`, so `sbx` works from any terminal — `sbx install` doesn't do it for you.
3. Run `sbx install`.

To remove sbx later: `sbx uninstall`, then delete the folder.

## Quickstart

```
cd C:\code\my-project
sbx init                      # creates .sandbox\config.json
notepad .sandbox\config.json  # optional: adjust mounts, shell, network
sbx start                     # opens a sandboxed shell in this terminal
exit                          # ends the session
```

To run Claude Code in the sandbox, give it a token and Anthropic network access — see [credentials](docs/credentials.md).

Prefer menus? Run `sbx` alone for the [TUI](docs/tui.md).

## Docs

- [Configuration](docs/configuration.md) — mounts, shell, network, env vars.
- [Credentials](docs/credentials.md) — Claude Code, GitHub, SSH.
- [CLI](docs/cli.md) — every command.
- [TUI](docs/tui.md) — the fullscreen UI.
- [Security](docs/security.md) — what a sandbox can reach, and the known limitations.

## Development

The project uses spec-driven development; see `specs/`.

Needs the .NET 10 SDK; the package step also needs Python 3 (stdlib only) and MSYS2 for `ptybridge.exe`.

- `dotnet build` and `dotnet test` — unit tests (`Sbx.Engine.Tests`, `Sbx.Tests`).
- Build the zip `artifacts/sbx-<version>.zip` — run in order; each step needs the previous one's output:
  1. `python tools/build_runtime.py` — patched `msys-2.0.dll` → `artifacts/runtime/`. Takes 10–20 min; needs the MSYS2 packages listed in its docstring.
  2. `python tools/build_ptybridge.py` — `ptybridge.exe` → `artifacts/ptybridge/`.
  3. `python tools/build_bundle.py` — the Git bundle (PortableGit + both of the above) → `artifacts/bundle/git/`.
  4. `python tools/package.py` — publishes `sbx.exe` and zips it with the bundle. Version from `Directory.Build.props`.

  Steps 1–3 only need rerunning when their inputs change (pinned runtime commit, `tools/runtime-patches/`, PortableGit tag, `src/ptybridge/ptybridge.c`).
- System tests: see `tests/Sbx.SystemTests/README.md` (opt-in; uses its own sbx data folder, so your sandboxes survive).
