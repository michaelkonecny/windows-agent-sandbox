# Workaround `intel-z7`

Goal: Intel compilers keep their debug info in the sandbox, and their projects build incrementally — Debug builds of Intel Fortran (`ifort`) and Intel C++ Classic (`icl`) projects.

Listed in [spec](../../spec.md), Workarounds. Evidence: [results](../evidence/vs-cpp-build/experiment-pipe-hook/results.md), Follow-up: k2fem.sln.

## What it fixes

- Gap: the PDB server (`mspdbsrv`, which writes compiler PDBs for several compiler processes, reached over local RPC) registers its endpoint in the container's namespace, and its clients don't find it ([analysis](../evidence/vs-cpp-build/analysis.md), PDB server).
- Symptom 1: `ifort` and `icl` write their compiler PDB through it — each file prints `error code 23 (returned by OpenValidateX) opening pdb`, waits out a timeout and loses its debug info; the build still reports success.
- Symptom 2: the compiler PDB (`vc143.pdb`) is never written, but Intel's MSBuild task records it as an output of every file, finds it missing and recompiles every file on every build.
- Remove when: compilers reach the container's own `mspdbsrv`.

## How it fixes it

- Compilers: append `/Z7` to every `ifort` / `icl` command line. `/Z7` puts debug info in each `.obj`, which needs no PDB server; the linker still writes the program's PDB.
- MSBuild: before compiling an Intel C++ project, switch a `ProgramDatabase` / `EditAndContinue` debug format to `OldStyle` (`/Z7`), so no compiler PDB is tracked.
- Measured on k2fem's `k2fem2D` (`icl`, 93 files): rebuild 91 errors → 0, 5.6 → 2.2 min; no-change build 91 files recompiled (2.3 min) → 0 (2.4 s).
- Notes:
  - MSVC `cl` isn't covered — it writes its PDB itself unless `/FS` or `/MP` routes it through the server.
  - The command line differs from the host's (`/Z7` vs the project's `/ZI`), so the first build after switching between host and sandbox recompiles.
  - devenv still hands such a project to MSBuild on a no-change build, which compiles nothing.

## How it is implemented

- Session variables (spec, Session environment):
  - `__INTEL_POST_FFLAGS` / `__INTEL_POST_CFLAGS` = `/Z7` — options `ifort` / `icl` append to every command line ([Intel, Fortran](https://www.intel.com/content/www/us/en/docs/fortran-compiler/developer-guide-reference/2024-2/supported-environment-variables.html); `icl` 2022.1 reads `__INTEL_POST_CFLAGS`, seen in the binary, not found documented). The config's `environment` sets one → sbx appends ` /Z7` to that value.
  - `ForceImportAfterCppTargets` = the install folder's `msbuild\sbx-intel-z7.targets` — an MSBuild property (MSBuild reads environment variables as properties) that `Microsoft.Cpp.Current.targets` imports into every C++ project.
- Must not: share `ForceImportAfterCppTargets` — `intel-z7` on and the config's `environment` sets it → start refused, naming the variable. One value would silently override the other; MSBuild takes only one forced import. `intel-z7` off → yours to set. The flag variables are shared: sbx appends ` /Z7` to the config's value.
- `src/msbuild/sbx-intel-z7.targets`: target `SbxIntelZ7`, before `ClCompile`, for `PlatformToolset` starting `Intel C++`. Shipped by `tools/package.py`; path in `InstallLayout.IntelZ7Targets`.
- Engine: `Workaround.IntelZ7`; `EnvironmentBuilder` sets the variables and refuses the clash. Not a hook workaround — no [workaround-hooks DLL](../workaround-hooks-dll-spec.md).
- Tests: E83, E84.
