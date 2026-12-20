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

Setup refuses Windows older than build 26100 or a non-x64 machine. On any other unsupported machine Setup installs, but `sbx start` refuses, naming what's missing.

## Install

1. Download `sbx-win-Setup.exe` from the [latest release](https://github.com/michaelkonecny/windows-agent-sandbox/releases/latest).
2. Run it. No admin prompt. Windows may warn that it protected your PC — the installer isn't code-signed; choose More info → Run anyway.
3. Setup installs sbx to `%LOCALAPPDATA%\sbx`, adds it to your user `PATH` and opens the [TUI](docs/tui.md). `sbx` works in terminals you open afterwards.

Updates: `sbx start`, `sbx list`, `sbx status` and the TUI tell you when a newer release is out (checked at most once a day); run `sbx update` to install it.

To remove sbx: Settings → Apps → sbx → Uninstall. That also removes every sandbox and sbx's data; project folders and configs are not touched.

## Quickstart

```
cd C:\code\my-project
sbx init                      # creates .sbx\config.json
notepad .sbx\config.json      # optional: adjust mounts, shell, network
sbx start                     # opens a sandboxed shell in this terminal
exit                          # ends the session
```

To run Claude Code in the sandbox, give it a token and Anthropic network access — see [credentials](docs/credentials.md).

Prefer menus? Run `sbx` alone for the [TUI](docs/tui.md).

## Docs

- [Configuration](docs/configuration.md) — mounts, shell, network, env vars, launch command; user settings.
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
