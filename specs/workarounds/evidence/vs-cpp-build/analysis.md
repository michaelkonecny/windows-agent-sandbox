# VS C++ build in a sandbox — Pre-spec analysis

## Problem

Building a Visual Studio C++ solution (`.sln` + `.vcxproj`) inside an sbx sandbox. The obvious command, `msbuild x.sln /m`, hangs forever. Agents and CI scripts often add `/m`, so a user's first try fails with no error message.

Sample used: `poc/vs-cpp-sln/` (gitignored, local only). Two projects, static lib `mathlib` (3 files) and console `app`, toolset v143, x64. Built with VS 2022 Community 17.1, MSVC 14.31, on Windows 11 build 26300 with sbx 0.1.0. Probe scripts in `poc/vs-cpp-sln/probes/` reproduce every finding below.

Terms:
- MSBuild node — a process that builds projects. `/m:N` starts up to N−1 extra `MSBuild.exe` worker processes, and the main process talks to them over named pipes `\\.\pipe\MSBuild<pid>`. `/m:1` (and no `/m` at all) builds everything in the main process.
- Node reuse (`/nr`) — worker nodes stay alive after the build, for the next build to reuse.
- `mspdbsrv.exe` — MSVC's PDB server. `cl` starts it, then routes its writes to a program database (PDB, the debug-symbol file) through it over RPC, so that parallel compiles can share one PDB.
- `/Zi`, `/ZI` — debug info in a separate PDB. `/Z7` — debug info inside each `.obj`; the linker still writes a full PDB.
- `/FS` — force PDB writes through `mspdbsrv`. `/MP` (several files compiled in parallel by one `cl`) turns `/FS` on by default ([/FS docs](https://learn.microsoft.com/en-us/cpp/build/reference/fs-force-synchronous-pdb-writes), [cpp-docs source](https://github.com/MicrosoftDocs/cpp-docs/blob/main/docs/build/reference/fs-force-synchronous-pdb-writes.md)).
- `CL`, `_CL_` — env vars `cl` reads as extra options: `CL` before the command line, `_CL_` after it. The rightmost conflicting option wins ([CL environment variables](https://learn.microsoft.com/en-us/cpp/build/reference/cl-environment-variables)).

## Findings

| build step or mode | host | sandbox, VS 2022 (MSVC 14.31) | sandbox, VS 2026 Build Tools (MSVC 14.52) |
| --- | --- | --- | --- |
| `msbuild /m:1`, Debug `/ZI` and Release `/Zi` | not run (`/m` builds) | builds | not run |
| incremental rebuild (`Tracker.exe` file tracking) | not run | builds; only the touched `.cpp` recompiles | not run |
| `msbuild /m` or `/m:2`, any `/nr` | builds | hangs; still hung after 330 s, killed | hangs |
| `cl /Zi /FS` | builds | `C1902` after a wait | `C1902` |
| `cl /Zi /MP2` | builds | `C1902` | not run |
| `msbuild /p:UseMultiToolTask=true` (adds `/FS`) | builds | `C1902` | not run |
| `cl /Z7 /MP2`, then `link /DEBUG` | not run | builds; PDB written | not run |
| `vswhere` | finds VS | finds nothing (`[]`) | not run |
| `dotnet msbuild` of a `.vcxproj` | `MSB4278`: C++ needs `MSBuild.exe` | not run | not run |

### Named pipes: `WaitNamedPipe` misses the container's namespace

Confidence: high (measured, single machine).

In a sandbox, a process can't connect even to a pipe it just created itself. Raw Win32 probe (`probes/pipe-win32.ps1`) for the plain name `\\.\pipe\X`:
- `CreateNamedPipe` → silently placed at `\Device\NamedPipe\Sessions\1\AppContainerNamedObjects\<container SID>\X`.
- `CreateFile` (open) → same redirected path; works.
- `WaitNamedPipe` → `ERROR_FILE_NOT_FOUND`; not redirected.
- All three with `LOCAL\X` → redirected consistently; works.

.NET Framework's `NamedPipeClientStream.Connect` calls `WaitNamedPipe` first and treats file-not-found as "server not up yet", so it polls until it times out (`probes/pipe-dotnet.ps1`: times out for every pipe access list tried, including `ALL APPLICATION PACKAGES`). `MSBuild.exe` is a .NET Framework program, so its handshake with worker nodes always fails. Comm traces (`MSBUILDDEBUGCOMM=1`) show "Failed to connect to pipe MSBuild<pid>. The operation has timed out." every 30 s, with a new worker started each time, without end. The `.NET Framework calls WaitNamedPipe first` step is inferred from the identical timeout, not read from source.

Same with VS 2026 Build Tools' MSBuild. `dotnet msbuild` (.NET, whose `Connect` may differ) can't build C++ projects at all, so switching runtimes is no way out.

### PDB server: `cl` can't reach the `mspdbsrv` it starts

Confidence: high that it fails; high that the server's endpoint is redirected; medium-high that the client misses it (inferred).

Seen from the host: `cl` in the sandbox starts `mspdbsrv.exe -start -spawn` (also in the sandbox), then waits, then fails with `C1902: Program database manager mismatch`. Plain `/Zi` works because `cl` then writes the PDB itself. Anything that routes PDB writes through `mspdbsrv` breaks: `/FS`, `/MP` with `/Zi`, `UseMultiToolTask`. A custom `_MSPDBSRV_ENDPOINT_` (an env var that names a separate server instance) makes no difference.

Cause, measured in two steps:
- Not an access denial. The same `cl /Zi /FS` under a bare MXC policy with `captureDenials` (MXC's denial recorder; `mode: allow` lets every otherwise-denied access through and logs it) still fails with `C1902`. The recorded denials are registry, certificate, VS telemetry and `C:\ProgramData` reads, the same set under `mode: block`. Run: `experiments_output/mxc-spikes/pdbsrv-denials_rep1`.
- The endpoint lands in the container's namespace. `mspdbsrv` talks `ncalrpc` (local RPC over ALPC ports, kernel message ports; strings in `mspdbsrv.exe` / `mspdb140.dll`). Listing kernel object folders (`probes/rpc-namespace.ps1`): on the host its port is `\RPC Control\mspdb_14.31.31107.0_rtl_64_<suffix>`; in the sandbox the same name appears under `\Sessions\1\AppContainerNamedObjects\<container SID>\RPC Control`. The global `\RPC Control` isn't even listable from the sandbox (`STATUS_ACCESS_DENIED`).

So it's the same shape as the pipes: the server registers in the container's namespace, and `cl`'s client (`RpcBindingFromStringBinding` with `ncalrpc`) evidently looks elsewhere, waits ("timeout waiting for mspdbsrv.exe" in `mspdb140.dll`), then gives up. The client side is inferred from the timeout; it isn't observed directly.

### VS instance registry is unreadable

Confidence: high.

`vswhere` and the VS Setup Configuration COM API read `C:\ProgramData\Microsoft\VisualStudio` (the COM DLL in `Setup\x64\`, instance records in `Packages\_Instances\`). The sandbox can't read `C:\ProgramData`, so `vswhere` returns `[]`. Effects: the `vcvars64.bat` banner prints `Visual Studio 2022 Developer Command Prompt vError: Unknown error` (cosmetic). Tools that locate VS through `vswhere` or the Setup API would also fail: CMake's Visual Studio generators, vcpkg, node-gyp and similar. That list is inferred; none were run.

A read-only mount of `C:/ProgramData/Microsoft/VisualStudio` fixes it: `vswhere` then finds VS 2022.

### Upward search into unmounted ancestors

Confidence: high (seen once, with VS 2026).

MSBuild and NuGet look for `Directory.Build.props`, `Directory.Packages.props` and similar files in every parent folder of the project. The sandbox can list names in folders on the path to a mount ([spec](../../../spec.md#L124)), so the file is found, but reading it is denied → `MSB4024`, and the build stops. Hit by the sample because it sits inside the sbx repo, whose root has both files. The sample's empty `Directory.Build.props` stops the search for VS 2022; VS 2026's `NuGet.props` still reached the root `Directory.Packages.props`. Real repos sandboxed at their root don't hit this.

### Working recipe, no project edits

Verified in the sandbox: clean Debug + Release, both run, 11 s total.

```json
{
  "mounts": [
    { "source": ".", "mode": "rw" },
    { "source": "C:/ProgramData/Microsoft/VisualStudio", "mode": "ro" }
  ],
  "shell": "cmd",
  "network": "none",
  "environment": { "CL": "/MP", "_CL_": "/Z7" }
}
```

Then `vcvars64.bat` and `msbuild x.sln` with no `/m`.

- Build every project on one MSBuild node: omit `/m`, or pass `/m:1`.
- Compile in parallel within a project with `CL=/MP` — `mathlib`'s three files ran as child `cl` processes.
- Override `/Zi` / `/ZI` with `_CL_=/Z7` — `/MP` then needs no `mspdbsrv`. Each override prints warning `D9025`, which stays a warning under `/WX` (checked on the host).

Costs:
- No parallelism across projects. For solutions with many small projects this is the big loss; `/MP` only helps projects with many files.
- `/Z7` puts debug info in every `.obj`, so objects and static libs get bigger (inferred, not measured). No Edit and Continue, which is irrelevant for command-line builds.
- `CL` / `_CL_` apply to every `cl` run in the sandbox, CMake and other build systems included. Microsoft advises against setting them globally ([CL environment variables](https://learn.microsoft.com/en-us/cpp/build/reference/cl-environment-variables)).

### devenv.com: hangs, out-of-process MSBuild node

Confidence: high (measured, 4 runs).

Why it matters: Intel Fortran projects (`.vfproj`) build only through `devenv`; MSBuild can't build them ([Intel forum](https://community.intel.com/t5/Intel-Fortran-Compiler/msbuild-Visual-Studio-Build-Tools-with-intel-fortran/m-p/1528107), [Intel forum](https://community.intel.com/t5/Intel-Fortran-Compiler/msbuild/m-p/1057124)). Intel oneAPI isn't installed on the test machine, so Fortran itself is untested.

`devenv.com vscppsample.sln /Build "Debug|x64"` (`probes/devenv.cmd`), with the working recipe's config:

| step | host | sandbox |
| --- | --- | --- |
| start to "Build started" | under 14 s (whole build 14 s) | 68 s |
| ServiceHub | runs | `Package 'Global Hub Client Package' failed to load`; controller restarted once |
| C++ project build | builds | hangs at the first project; killed at 120 s and 300 s |

- devenv (`devenv.exe`) asks MSBuild for node ID 2 and starts `MSBuild.exe /nodemode:1 /nodeReuse:true`; each connect to `\\.\pipe\MSBuild<pid>` times out after 30 s, then a new node is started — the Named pipes failure.
- Setting "maximum number of parallel project builds" to 1 (`VsRegEdit set local HKCU General MaxConcurrentBuilds dword 1`, in the sandbox profile's VS hive) doesn't help: devenv still asks for node 2. So VS 2022 builds C++ projects out of process regardless. The IDE DLLs contain `isOutOfProcBuild` / `DisableInProcNode`; what sets them wasn't found (no documented switch).
- Slow startup: inferred to be ServiceHub's own pipe connections timing out, by the same mechanism. Not traced.
- Seen once: `devenv.com` exiting at once with `0xC0000008` (`STATUS_INVALID_HANDLE`), right after the `VsRegEdit` calls in the same session; not reproduced.

Open: whether Intel's Fortran build engine runs inside `devenv.exe` (no MSBuild node — would avoid the hang for Fortran projects) or hands work to MSBuild. A mixed C++/Fortran solution would still hang on its C++ projects.

Registry denials. Confidence: high for the list, medium for which key breaks sign-in.

Another session building a real solution (`k2fem.sln`: 27 `.vcxproj` + 20 `.vfproj`) in sbx hit worse: on a fresh profile, devenv stopped at modal dialogs ("ConnectedUserPackage did not load correctly", "Could not start Visual Studio … `SecurityException`") and never loaded the solution. Its ActivityLog showed `ConnectedUserPackage` failing in `CheckAndResetUserTokenStorage` with "Requested registry access is not allowed". The same error is in this sandbox's ActivityLog, but here the build went on to "Build started".

`devenv.com` under MXC `captureDenials` (`mode: block`, fresh profile, no network; run `experiments_output/mxc-spikes/devenv-denials_rep1`) recorded 44 denials. All are reads; the VS-relevant ones:
- devenv: `HKCU\SOFTWARE\Microsoft\VSCommon` (VS account and token store — the likely key behind `CheckAndResetUserTokenStorage`, inferred from the name); `HKCU\Software\Microsoft\VisualStudio\17.0_<instance>`, `…\RemoteSettings\…` (feature flags), `…\Telemetry`, `…\ABExp`; `HKCU\SOFTWARE\Microsoft\SQMClient`.
- VS update check (`BackgroundDownload.exe`, inferred from what it reads): `HKCU\SOFTWARE\Microsoft\DevDiv`, `…\DeveloperTools`.
- Files outside the grants: `desktop.ini` in the real profile's Documents, Music and similar; the VS installer's `ChannelManifest.json` in Downloads.

AppContainers read HKCU keys only where the key's ACL allows it; MXC's 1.0.0 policy has no registry grants. Opening these keys would mean changing ACLs in the user's real HKCU — against "sbx changes no file permissions", and it would expose VS account tokens to every AppContainer.

`captureDenials` stands in for Process Monitor here: it lists denied registry keys, files and capabilities per PID (no process names).

### k2fem: C++ + Intel Fortran solution, building in the sandbox

Confidence: high (measured: clean, no-change and one-file incremental builds).

Goal: `k2fem\k2fem.vfproj` (Debug|x64) of `k2fem.sln` inside a sandbox. Its dependencies: `k2femmkl`, `freeload` (Fortran, `.vfproj`) and `nasread`, `SolverPipeWin`, `NanoCompat` (C++, `.vcxproj`). Compiler picked by the VS integration: Intel Fortran Compiler Classic 2021.6.0 (`ifort`). Files: `poc/k2fem/` (gitignored, local only).

Config, passed with `--config` so nothing lands in the k2fem repo:

```json
{
  "mounts": [
    { "source": ".", "mode": "rw" },
    { "source": "C:/ProgramData/Microsoft/VisualStudio", "mode": "ro" },
    { "source": "C:/Users/michael/code/sandbox/poc/k2fem", "mode": "ro" }
  ],
  "shell": "cmd",
  "network": "none",
  "environment": { "__INTEL_POST_FFLAGS": "/Z7" }
}
```

Build (`poc/k2fem/build-k2fem.cmd`, from the repo root):
1. Build the C++ dependencies with `MSBuild.exe k2fem.sln /m:1 /nr:false /p:Configuration=Debug /p:Platform=x64 "/t:nasread;SolverPipeWin;NanoCompat"`.
2. Build the project with `devenv.com k2fem.sln /Build "Debug|x64" /Project "k2fem\k2fem.vfproj"`.

| run (sandbox) | C++ step | devenv step | total |
| --- | --- | --- | --- |
| clean (C++ `Rebuild`, Fortran intermediates deleted) | 126 s | 3 Fortran built, 3 C++ up to date, 0 errors | 251 s |
| no changes | 5 s | 6 up to date | 78 s |
| one `.cpp` and one `.f90` touched | 7 s, that file only | that file + relink only | 81 s |

Host reference: `devenv /Rebuild` of the same project and dependencies, about 2–2.5 min (one run).

Why each piece:
- Build C++ outside devenv — devenv builds every C++ project on an out-of-process MSBuild node, which hangs (see devenv.com). devenv only skips the C++ projects when its fast up-to-date check passes.
- Leave `CL` / `_CL_` unset — `_CL_=/Z7` drops the compiler PDB, and devenv's up-to-date check then reports "build output `…\vc143.pdb` is missing" and rebuilds on the hanging node. Plain `/Zi` works because one `cl` process writes its own PDB. These three projects don't enable `/MP`; one that does would need it switched off. Cost: serial compiles, ~1.8 s per file (`nasread`: ~60 files).
- Set `__INTEL_POST_FFLAGS=/Z7` — `ifort /debug:full /Fd…\vc170.pdb` waits ~60 s per project, then prints `error code 23 (returned by OpenValidateX) opening pdb` for every file; the build still links and reports success, but counts the errors and loses compiler debug info. `__INTEL_POST_FFLAGS` appends options to every `ifort` command line ([Intel docs](https://www.intel.com/content/www/us/en/docs/fortran-compiler/developer-guide-reference/2024-2/supported-environment-variables.html)); with `/Z7` the debug info goes into the `.obj`, the linker still writes the PDB (checked on a sample: linked, ran, 9 MB PDB). Intel's up-to-date check doesn't miss `vc170.pdb`.
- Fortran builds inside `devenv.exe` — Intel's build engine needs no MSBuild node, so `.vfproj` projects don't hang.

Not covered:
- `Prebuild` (`py -3 .githooks/set_hooks_path.py && py -3 build_scripts/set_version_number.py`): its outputs already existed in the clone. In a sandbox, `python.exe` runs with ro mounts of `~/AppData/Local/Programs/Python/Python314` and `…/Launcher`, but `py` says "No installed Python found!" — it finds installs through HKCU registry keys (inferred: unreadable from the AppContainer). Run the two scripts with `python.exe` directly instead.
- Release, the rest of the solution, running the built `k2fem64d.exe`.

Costs per session:
- devenv spends ~55 s before "Build started" in every session: its private registry hive and component cache live under `%LOCALAPPDATA%`, which in an AppContainer is the per-container `…\AppData\Local\Packages\sandbox.{GUID}\AC` — a new GUID, so a new first launch, each session.
- Those per-session folders stay in the sandbox profile: 11 after this work, ~22 MB each for devenv sessions, 192 MB in all. sbx doesn't clean them up.

## Relevant code & prior art

- [results.md](../../../mxc/experiment-feasibility/results.md#L179) — feasibility S3 built an MSVC `.sln` in MXC, incremental included; FileTracker DLL injection works.
- [s3.py](../../../../poc/mxc-feasibility/drivers/s3.py#L96) — that build ran `msbuild` without `/m`, which is why the pipe problem went unseen.
- [results.md](../../../mxc/experiment-feasibility/results.md#L199) — why ancestors must be listable and the profile short (MSBuild's `GetShortPathName`, MAX_PATH); already in the spec.
- [spec.md](../../../spec.md#L257) — profile layout MSBuild's FileTracker needs; the sandbox already provides it.
- [appcontainer-default-access.md](../../../mxc/appcontainer-default-access.md#L23) — named pipes were explicitly not covered by the access survey.
- [spikes.md](../../../mxc/spikes.md#L154) — host-to-container pipes were studied (credential relays); container-internal pipes weren't.
- MXC containment policy 1.0.0 — no setting for pipes, named objects or RPC. `processContainer` has `leastPrivilege`, `capabilities`, `learningMode`, `captureDenials`, `enumeratePaths`, `ui` ([policy.md](https://github.com/microsoft/mxc/blob/main/docs/containment-policy/1.0.0/policy.md)).
- Windows docs: AppContainers get their own named-object namespace; pipes in packaged apps should use `LOCAL\` ([Pipe names](https://learn.microsoft.com/en-us/windows/win32/ipc/pipe-names)).

## Constraints & invariants

- `MSBuild.exe` is .NET Framework, and C++ builds can't use .NET MSBuild. Its pipe client code can't be changed from outside.
- Each session is one AppContainer; isolation from the host and other sandboxes must not loosen ([security](../../../../docs/security.md)).
- No admin rights, no machine-wide changes.
- MXC exposes no pipe or named-object knob; a platform fix comes from Microsoft.

## Options considered

### Option A — document the recipe

Role: tell users how to build MSVC solutions today; no sbx code.

- Holds: a docs page (or a section in [configuration](../../../../docs/configuration.md)) with the config above; known limitations in [security](../../../../docs/security.md): `msbuild /m` hangs, `/FS` / `/MP`+`/Zi` fail with `C1902`.
- Notes: cheapest; users must find it. Agents still try `/m` unless a project `CLAUDE.md` says otherwise.

### Option B — grant `C:\ProgramData\Microsoft\VisualStudio` read-only by default

Role: make VS discovery (`vswhere`, Setup API) work in every sandbox, like `C:\Program Files`.

- Notes: the folder holds VS install metadata and the setup COM DLL — low sensitivity, but it's a widening of the default grants. Skip when the folder doesn't exist.
- Must not: grant the rest of `C:\ProgramData`.

### Option C — an MSVC preset in `sbx init`

Role: write the recipe config for C++ projects, e.g. `sbx init --msvc`, or detect a `.sln` with `.vcxproj`.

- Notes: hides `CL` / `_CL_` from users who never read docs; those vars are global to the sandbox, so opt-in is safer than detection.

### Option D — report the pipe and PDB-server gaps to MXC

Role: get `WaitNamedPipe` (and `mspdbsrv`'s RPC) to resolve names the way `CreateNamedPipe` / `CreateFile` do inside a process container.

- Holds: minimal repro, `probes/pipe-win32.ps1` (create + `WaitNamedPipe` in one process), plus the MSBuild symptom.
- Holds too: `probes/rpc-namespace.ps1` (the `mspdbsrv` endpoint in the container's `RPC Control`) and the `captureDenials` `mode: allow` run showing no access denial is involved.
- Notes: the only route to `/m` and `/FS` without hacks. Timeline outside our control.

### Option E — hook `WaitNamedPipeW` inside the sandbox

Role: inject a DLL into sandboxed processes that rewrites `WaitNamedPipeW` names to `LOCAL\` (or skips the wait).

- Notes: would fix MSBuild `/m` and devenv's C++ builds, and likely ServiceHub (inferred); doesn't fix `mspdbsrv` (RPC, a different API to hook). Injecting into every process is fragile and looks like malware to AV/EDR. Only worth it if devenv in a sandbox is a must and MXC won't fix the gap.

### Option F — warn on unreadable `Directory.*` ancestors

Role: `sbx start` warns when a parent folder of the project, outside its mounts, contains `Directory.Build.props`, `.targets`, `Directory.Packages.props` or `Directory.Build.rsp`.

- Notes: cheap; turns a confusing `MSB4024` into an actionable message. Rare in practice.

### Option G — host build broker

Role: build on the host, outside the sandbox: the agent asks, a host-side `sbx` process runs a fixed, allowlisted command (e.g. `devenv.com <sln> /Build <cfg>`) on the project folder and returns the log.

- Notes: builds anything, unchanged, including solutions whose C++ projects can't be built ahead of devenv. The split build (see k2fem) covers k2fem without it. Fits the planned credential relays (named pipes the session's `sbx start` answers).
- Notes: a sandbox escape by design — the build runs the project's own code (pre-build steps, scripts, custom build rules) with full user rights, and the agent can edit that code. Acceptable only if the user treats "build" as trusted, like CI.

## Open questions for the user

- [ ] sbx: reuse or clean up the per-session `Packages\sandbox.{GUID}\AC` folders? Reuse would also keep VS's first-launch state (~55 s per devenv session).

- [ ] Ship the recipe as docs only (A), or also default-grant the VS folder (B) and/or add an init preset (C)?
- [ ] Is widening default grants to `C:\ProgramData\Microsoft\VisualStudio` acceptable for the security story?
- [ ] File the MXC issue (D)? It's outward-facing and would publish the repro; your call.
- [ ] Is single-node build speed acceptable for your real solutions? Measure a representative IDEA StatiCa solution in a sandbox vs `/m` on the host before deciding whether D is urgent.
- [ ] Other C++ toolchains (CMake + Ninja: no MSBuild nodes, but it may still hit the PDB-server failure; not checked) — in scope?
- [ ] Turn the k2fem split build (C++ via MSBuild, then devenv) into a documented recipe or an sbx preset?

## Recommendation

Do A now and C as opt-in. B is likely worth it but is a security-story change. File D: it's the only real fix for `/m`, `/FS` and devenv C++ builds, and the pipe repro is ten lines. Don't do E: `.vfproj` projects build inside devenv without an MSBuild node, so the split build (see k2fem) covers mixed solutions.
