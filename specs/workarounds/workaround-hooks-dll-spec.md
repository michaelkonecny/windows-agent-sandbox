# workaround-hooks DLL

Listed in [spec](../spec.md), Workarounds.

Role: carries the API hooks of the hook workarounds — `wait-named-pipe`, `find-named-pipe`, `vs-common-registry`, `vs-unicode-output`, `claude-voice`; one DLL, each hook switched on by its own workaround.

- Holds: `workaround-hooks\x64\workaround-hooks.dll`, `workaround-hooks\x86\workaround-hooks.dll` and the launcher `workaround-hooks\x64\with-hooks.exe` in the install folder, built from `src/workaround-hooks` by `tools/build_workaround_hooks.py` (Detours, MIT; notice in `workaround-hooks\THIRD-PARTY-NOTICES.txt`).
- Both DLL builds needed: the CLR loads the one matching the process — devenv's identity host (`ServiceHub.IdentityHost.exe`) is 32-bit and needs `wait-named-pipe`, `find-named-pipe` and `vs-common-registry`.
- Loading, two ways:
  - As a CLR profiler, into every .NET Framework process of the session, when any profiler-loaded hook workaround is on (all but `claude-voice`). Hooks attached in the profiler's `Initialize`.
  - By the launcher (Detours `DetourCreateProcessWithDllsW`), into the program it starts — sbx's `claude` with `claude-voice` on ([claude-voice](claude-voice/spec.md)). Hooks attached in `DllMain`; the DLL exports ordinal 1, as Detours requires.
  - Session variables: see [spec](../spec.md), Session environment.
- Hooks: only those `SBX_WORKAROUND_HOOKS` names, and only in AppContainer processes; elsewhere the DLL loads and does nothing. Profiler-loaded hooks attach on the profiler path only, `claude-voice`'s on the launcher path only.
- Must not: share its variables — refuse the start, naming the variable, when the config's `environment` sets one sbx sets for the workarounds that are on: `COR_ENABLE_PROFILING` or any `COR_PROFILER*` (a profiler-loaded hook workaround on), `SBX_WORKAROUND_HOOKS` (any hook workaround on), `SBX_CLAUDE_LAUNCHER` (`claude-voice` on). One value would silently override the other, and a process loads only one profiler. Not set by sbx → yours to set.
- Notes: loading a DLL through `COR_PROFILER` is MITRE ATT&CK T1574.012; the CLR logs event 1022 per profiled process. Starting a process with a DLL added to its imports is how Detours' own `withdll` sample works. Only .NET Framework processes and the launcher's child load it — native tools are reached only through what the hooks change in their parents.
