# Workaround `vs-common-registry`

Goal: devenv's sign-in packages load in the sandbox without registry access to the user's Visual Studio account state.

Listed in [spec](../../spec.md), Workarounds. Evidence: [results](../evidence/vs-cpp-build/experiment-pipe-hook/results.md), Follow-up: k2fem.sln.

## What it fixes

- Gap: `HKCU\Software\Microsoft` lets every AppContainer read the key itself but not its subkeys; `VSCommon` below it is closed to the container.
- Symptom: `ConnectedUserPackage` opens `VSCommon\ConnectedUser` (writable) and the ServiceHub identity service reads `VSCommon` (`EnableVSWAM`). .NET Framework turns the denial into a `SecurityException`; the package fails to load, and devenv reports it through the invalid-handle write that can crash it (see [`find-named-pipe`](../find-named-pipe/spec.md)).
- Remove when: devenv's packages tolerate a denied `VSCommon`, or the platform gives containers read access to it.

## How it fixes it

- A denied open of `HKEY_CURRENT_USER` `Software\Microsoft\VSCommon`, or a key below it, returns "not found" instead. Both callers treat a missing key as "nothing set".
- Notes: grants nothing — the key holds token-storage state, so the container still can't read it. Devenv in the sandbox runs signed out of its account features; `ConnectedUserManager` still logs a caught `UnauthorizedAccessException` from `CreateSubKey` (a create can't be answered "not found").

## How it is implemented

- [workaround-hooks DLL](../workaround-hooks-dll-spec.md), switched on by `vs-common-registry` in `SBX_WORKAROUND_HOOKS`.
- `src/workaround-hooks/workaround-hooks.cpp`: `HookRegOpenKeyExW` on `kernelbase!RegOpenKeyExW` — only `ERROR_ACCESS_DENIED`, only the predefined `HKEY_CURRENT_USER` handle.
- `src/workaround-hooks/registry_key.h`: `IsAtOrBelow` matches the key path.
- Engine: `Workaround.VsCommonRegistry`.
- Log: `registry #n HKCU\<key> denied, answered not found`.
- Tests: E86 (`tests/workaround-hooks/registry_key_test.cpp`); E80, E81.
