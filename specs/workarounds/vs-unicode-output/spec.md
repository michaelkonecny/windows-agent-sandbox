# Workaround `vs-unicode-output`

Goal: Visual Studio C++ builds in the sandbox don't crash `link.exe` when an incremental link falls back to a full link.

Listed in [spec](../../spec.md), Workarounds. Evidence: [results](../evidence/vs-cpp-build/experiment-pipe-hook/results.md), Follow-up: `link.exe` crash.

## What it fixes

- Gap: MXC turns on strict handle checking in the container — using an invalid handle raises `STATUS_INVALID_HANDLE` (`0xC0000008`) instead of returning an error.
- Trigger: inside Visual Studio, MSBuild's C++ tasks hand `cl` / `link` an output pipe handle in `VS_UNICODE_OUTPUT`. `link`'s restart for a full link leaves the child with the variable but not a usable handle.
- Symptom: on the host that's ignored; in the container it raises, `link`'s exception filter prints through the same handle, recurses and dies with `0xC0000005` (`MSB6006`).
- Remove when: `link` restarts with a valid output handle, or MXC stops enforcing strict handle checks.

## How it fixes it

- Removes `VS_UNICODE_OUTPUT` from every child's environment. The tools then write to stdout, which MSBuild captures as in a command-line build.
- Notes: needs a .NET Framework parent — devenv's MSBuild; only MSBuild's C++ tasks set the variable in VS 2022. Tool messages reach the IDE in the console code page instead of UTF-16.

## How it is implemented

- [workaround-hooks DLL](../workaround-hooks-dll-spec.md), switched on by `vs-unicode-output` in `SBX_WORKAROUND_HOOKS`.
- `src/workaround-hooks/workaround-hooks.cpp`: `HookCreateProcessW` on `kernelbase!CreateProcessW` — filters the given Unicode block, or a copy of the process's own environment when none is given, and adds `CREATE_UNICODE_ENVIRONMENT`.
- `src/workaround-hooks/env_block.h`: `WithoutVariable` filters a block (case ignored, every match).
- Engine: `Workaround.VsUnicodeOutput`.
- Log: `env #n without VS_UNICODE_OUTPUT: …`.
- Tests: `tests/workaround-hooks/env_block_test.cpp`; E80, E81.
