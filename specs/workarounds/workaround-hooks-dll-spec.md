# workaround-hooks DLL

Listed in [spec](../spec.md), Workarounds.

Role: carries the API hooks of the hook workarounds — `wait-named-pipe`, `find-named-pipe`, `vs-common-registry`, `vs-unicode-output`; one DLL, each hook switched on by its own workaround.

- Holds: `workaround-hooks\x64\workaround-hooks.dll`, `workaround-hooks\x86\workaround-hooks.dll` in the install folder, built from `src/workaround-hooks` by `tools/build_workaround_hooks.py` (Detours, MIT; notice in `workaround-hooks\THIRD-PARTY-NOTICES.txt`).
- Both builds needed: the CLR loads the one matching the process — devenv's identity host (`ServiceHub.IdentityHost.exe`) is 32-bit and needs `wait-named-pipe`, `find-named-pipe` and `vs-common-registry`.
- Loading: as a CLR profiler, into every .NET Framework process of the session, when any hook workaround is on. Session variables: see [spec](../spec.md), Session environment.
- Hooks: only those `SBX_WORKAROUND_HOOKS` names, and only in AppContainer processes; elsewhere the DLL loads and does nothing.
- Must not: share its variables — a hook workaround on and the config's `environment` sets `COR_ENABLE_PROFILING`, any `COR_PROFILER*` or `SBX_WORKAROUND_HOOKS` → start refused, naming the variable. One value would silently override the other, and a process loads only one profiler. No hook workaround on → yours to set.
- Notes: loading a DLL through `COR_PROFILER` is MITRE ATT&CK T1574.012; the CLR logs event 1022 per profiled process. Only .NET Framework processes load it — native tools are reached only through what the hooks change in their parents.
