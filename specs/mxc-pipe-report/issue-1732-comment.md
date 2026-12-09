# Draft comment for microsoft/mxc#1732

Target: https://github.com/microsoft/mxc/issues/1732 ("MSVC cl.exe /Zi /FS fails under MXC with C1902: Program database manager mismatch").

Public; can be posted now. Nothing here touches the material sent to MSRC. It answers the issue's "Details still needed" list and adds a diagnosis.

Attach, or paste from: `repro/cl-fs.cmd`, `repro/cl-fs-log.cmd`, `repro/rpc-probe.ps1`, `output/cl-fs.txt`, `output/cl-fs-log.txt`, `output/cl-fs-hostserver.txt`, `output/rpc-mspdbsrv.txt`, `output/policy-msvc.json`.

---

Reproduced on MXC 1.2.0 with a one-line source file. Details the issue asks for, then what we found: `cl` never talks to the `mspdbsrv` running in its own container, although that server's endpoint is reachable from the container.

**Environment**
- Windows 11 Pro N 26H2, OS build 26300.9974, x64
- MXC v1.2.0 (`wxc-exec.exe` 1.2.0+d666552e), `containment: process`, policy version 1.0.0
- VS 2022 Community 17.1.6, MSVC 14.31.31103 (`mspdbsrv` / `mspdb140.dll` 14.31.31107.0), x64-hosted x64 compiler
- Also fails the same way with VS 2026 Build Tools 18.12.1 (MSVC 14.52), seen through our own MXC-based launcher; not re-run under bare `wxc-exec`
- No CMake involved

**Invocation, source, output**

`t.cpp`: `int add(int a, int b) { return a + b; }`

```
cl /nologo /c /Zi /Fdzi.pdb /Fozi.obj t.cpp        -> exit 0 (cl writes the PDB itself)
cl /nologo /c /Zi /FS /Fdfs.pdb /Fofs.obj t.cpp    -> t.cpp: fatal error C1902: Program database manager mismatch; please check your installation
                                                      exit 2
```

Outside MXC both succeed. Through our launcher, `/MP` with `/Zi` and MSBuild with `UseMultiToolTask=true` (which adds `/FS`) fail the same way; anything that routes PDB writes through `mspdbsrv` does.

Policy (`vcvars64.bat` path passed in `VCVARS`; `enumeratePaths` is needed for `cmd`/`vcvars64.bat`, not for the bug):

```json
{
  "version": "1.0.0",
  "containment": "process",
  "process": { "timeout": 120000, "inheritDefaultEnv": true,
               "env": ["VCVARS=C:\\Program Files\\Microsoft Visual Studio\\2022\\Community\\VC\\Auxiliary\\Build\\vcvars64.bat"] },
  "filesystem": {
    "readwritePaths": ["C:\\mxc-pipe-repro"],
    "readonlyPaths": ["C:\\Program Files\\Microsoft Visual Studio\\2022\\Community", "C:\\Program Files (x86)\\Windows Kits"]
  },
  "ui": { "disable": false },
  "telemetry": { "enabled": false },
  "processContainer": { "filesystem": { "enumeratePaths": ["C:\\"] } }
}
```

```
wxc-exec.exe policy.json -- C:\Windows\System32\cmd.exe /c C:\mxc-pipe-repro\cl-fs.cmd
```

**Diagnosis**

`mspdbsrv` is MSVC's PDB server. `cl /FS` starts it (if none is running) and sends PDB writes to it over `ncalrpc` (local RPC over ALPC ports). Its endpoint is named `mspdb_<version>_rtl_64_<16 hex digits>`, here `mspdb_14.31.31107.0_rtl_64_0000000000057721`.

1. Not an access denial. With `captureDenials` in `mode: "allow"` (and no `mspdbsrv` running on the host) `cl /Zi /FS` still fails with C1902. (The denial log has no RPC, ALPC, pipe or `mspdb` entries, but that proves little: it has none either in the step 5 run where `cl` demonstrably used a host RPC port, so `captureDenials` doesn't seem to record ALPC port access.)
2. The server starts, and its endpoint lands in the container's own namespace. Started inside the container, `mspdbsrv` registers its ALPC port under `\Sessions\1\AppContainerNamedObjects\<container SID>\RPC Control\`, not the global `\RPC Control` (which the container can't list: `STATUS_ACCESS_DENIED`). The `mspdbsrv` that `cl` spawns stays running after the failure.
3. That endpoint is reachable from inside the container. A plain client (`RpcBindingFromStringBinding("ncalrpc:[mspdb_…]")` + `RpcMgmtIsServerListening`) in the same container gets `RPC_S_OK`, both unauthenticated and with `RpcBindingSetAuthInfoEx(RPC_C_AUTHN_WINNT, RPC_C_AUTHN_LEVEL_PKT_PRIVACY)`. A self-registered test endpoint behaves the same, in-process and from a child process.
4. `cl` doesn't reach it. We read the server's RPC calls-in counter (`RpcMgmtInqStats`) before and after one `cl /Zi /FS` against an already-running server:

   | where server and `cl` run | server calls-in before `cl` | server calls-in after `cl` | `cl /Zi /FS` result |
   | --- | --- | --- | --- |
   | host | 1 | 29 | exit 0 |
   | same MXC container | 1 | 2 | C1902 |

   Each counter read is itself one call, so on the host `cl` made 27 calls and in the container none.
5. `cl` looks for the server in the global namespace. With an `mspdbsrv` running on the host, the container's `cl /Zi /FS`:

   | `captureDenials` mode | host server calls added by the container's `cl` | result |
   | --- | --- | --- |
   | `block` | 0 | C1902 |
   | `allow` | 27 | exit 0, using the host's server; no server started in the container |

So the client side in `mspdb140.dll` resolves the endpoint in the global `\RPC Control`, while servers in the container register under the container's own `RPC Control`. A generic `ncalrpc` client in the same container finds the container's endpoint. We don't know why `mspdb140.dll` doesn't. It imports `RpcStringBindingComposeW`, `RpcBindingFromStringBindingW` and `RpcBindingSetAuthInfoExW`, the same calls our probe makes, and also uses named mutexes (`mspdb_mutex_…`) and events. Not tested: whether a plain AppContainer without MXC behaves the same.

**Workarounds**
- Use `/Z7` (debug info in each `.obj`; the linker still writes a full PDB). `/Z7` with `/MP` doesn't need `mspdbsrv`.
- MSBuild without editing projects: `set CL=/MP` and `set _CL_=/Z7` (`_CL_` is appended after the command line, so it overrides the project's `/Zi`; each override prints warning D9025).
- CMake ≥ 3.25: `CMAKE_MSVC_DEBUG_INFORMATION_FORMAT=Embedded`, with policy CMP0141 set to NEW before the first `project()` ([docs](https://cmake.org/cmake/help/latest/variable/CMAKE_MSVC_DEBUG_INFORMATION_FORMAT.html)).
- Plain `/Zi` without `/FS` and without `/MP` also works, but only while one `cl` at a time writes each PDB.
