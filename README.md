# sbx - a sandbox for coding agents on Windows

The purpouse or this project is to be able to run coding agents safely on windows and reduce the risk of intellectual property leakage.

Inspired by devcontainers.

## Contributing

The project uses spec-driven development. See `specs/`.

## Build and test

Needs the .NET 10 SDK; the package step also needs Python 3 (stdlib only) and MSYS2 for `ptybridge.exe`.

- `dotnet build` and `dotnet test` — unit tests (`Sbx.Engine.Tests`, `Sbx.Tests`).
- `python tools/package.py` — builds `artifacts/sbx-<version>.zip` (sbx, the Git bundle, ptybridge).
- System tests: see `tests/Sbx.SystemTests/README.md` (opt-in; wipes sbx state on the machine).
