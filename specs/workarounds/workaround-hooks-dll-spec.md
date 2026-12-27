# workaround-hooks DLL

Listed in [spec](../spec.md), Workarounds.

Role: carries the API hooks of the hook workarounds — `wait-named-pipe`, `find-named-pipe`, `vs-common-registry`, `vs-unicode-output`, `claude-voice`; one DLL, each hook switched on by its own workaround.

- Holds: `workaround-hooks\x64\workaround-hooks.dll`, `workaround-hooks\x86\workaround-hooks.dll` and the launcher `workaround-hooks\x64\with-hooks.exe` in the install folder, built from `src/workaround-hooks` by `tools/build_workaround_hooks.py` (Detours, MIT; notice in `workaround-hooks\THIRD-PARTY-NOTICES.txt`).
- Both DLL builds needed: the runtime loads the one matching the process — devenv's identity host (`ServiceHub.IdentityHost.exe`) is 32-bit and needs `wait-named-pipe`, `find-named-pipe` and `vs-common-registry`.
- Loading, three ways:
  - As a CLR profiler, into every .NET Framework process of the session, when any profiler-loaded hook workaround is on (all but `claude-voice`). Hooks attached in the profiler's `Initialize`.
  - As a CoreCLR profiler, into every modern .NET process (.NET 5 and later) of the session, when `wait-named-pipe` is on. Same class, same `Initialize`; the runtime type comes from `ICorProfilerInfo3::GetRuntimeInformation` (`COR_PRF_CORE_CLR`).
  - By the launcher (Detours `DetourCreateProcessWithDllsW`), into the program it starts — sbx's `claude` with `claude-voice` on ([claude-voice](claude-voice/spec.md)). Hooks attached in `DllMain`; the DLL exports ordinal 1, as Detours requires.
  - Session variables: see [spec](../spec.md), Session environment.
- Hooks: only those `SBX_WORKAROUND_HOOKS` names, and only in AppContainer processes; elsewhere the DLL loads and does nothing. Profiler-loaded hooks attach on the profiler path only, `claude-voice`'s on the launcher path only. In a modern .NET process only `wait-named-pipe`'s — the others target Visual Studio's .NET Framework processes, so they stay out of every `dotnet` and `pwsh`.
- Must not: share its variables — refuse the start, naming the variable, when the config's `environment` sets one sbx sets for the workarounds that are on: `COR_ENABLE_PROFILING` or any `COR_PROFILER*` (a profiler-loaded hook workaround on), `CORECLR_ENABLE_PROFILING` or any `CORECLR_PROFILER*` (`wait-named-pipe` on), `SBX_WORKAROUND_HOOKS` (any hook workaround on), `SBX_CLAUDE_LAUNCHER` (`claude-voice` on). One value would silently override the other, and a process loads only one profiler. Not set by sbx → yours to set.
- Notes: loading a DLL through `COR_PROFILER` / `CORECLR_PROFILER` is MITRE ATT&CK T1574.012; the .NET Framework CLR logs event 1022 per profiled process (modern .NET: not checked). Starting a process with a DLL added to its imports is how Detours' own `withdll` sample works. Only .NET processes and the launcher's child load it — native tools are reached only through what the hooks change in their parents. NativeAOT programs have no CoreCLR and load no profiler.
