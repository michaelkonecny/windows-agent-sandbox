# Draft comment for microsoft/mxc#1732

Target: https://github.com/microsoft/mxc/issues/1732 ("MSVC cl.exe /Zi /FS fails under MXC with C1902: Program database manager mismatch").

Public; can be posted now. Nothing here touches the host-pipe finding. It answers the issue's "Details still needed" list and adds a diagnosis.

Everything below the line is the comment. Scripts and the console log are pasted in collapsed blocks, not attached: GitHub rejects `.ps1` attachments. The blocks are copies of `repro/` and `output/run-all.txt`: re-paste them after changing either.

---

Reproduced on MXC 1.2.0 with one-line source files. Below: the details the issue asks for, a diagnosis, workarounds, and a repro that needs only `wxc-exec.exe` and an MSVC install.

Short version: `cl` never gets a call through to the `mspdbsrv` it starts in its own container, although a generic `ncalrpc` client in the same container reaches that server. It isn't an access denial, and it doesn't look like a plain name-lookup miss either: with both a host server and a container server running, `cl` calls neither.

**Environment**
- Windows 11 Pro N 26H2, OS build 26300.10248, x64
- MXC v1.2.0 (`wxc-exec.exe` 1.2.0+d666552e), `containment: process`, policy version 1.0.0
- VS 2022 Community 17.1.6: MSVC 14.31.31103, `mspdbsrv.exe` / `mspdb140.dll` 14.31.31107.0, x64-hosted x64 compiler
- VS 2026 Build Tools 18.12.1: MSVC 14.52.37025, `mspdbsrv.exe` / `mspdb140.dll` 14.52.37029.0. Same results in every case below.
- No CMake involved

**Invocation, source, output**

`cl-fs.cmd` (pasted at the end) writes two one-line sources and compiles them five ways:

```
t.cpp:  int add(int a, int b) { return a + b; }
u.cpp:  int sub(int a, int b) { return a - b; }
```

| command | outside MXC | in MXC |
| --- | --- | --- |
| `cl /nologo /c /Zi /Fdzi.pdb /Fozi.obj t.cpp` | exit 0 | exit 0 |
| `cl /nologo /c /Zi /FS /Fdfs.pdb /Fofs.obj t.cpp` | exit 0 | C1902, exit 2 |
| `cl /nologo /c /Zi /MP2 /Fdmp.pdb t.cpp u.cpp` | exit 0 | C1902 for each file, exit 2 |
| `cl /nologo /c /Z7 /MP2 t.cpp u.cpp` | exit 0 | exit 0 |
| `cl /nologo /c /Z7 /FS /Foz7fs.obj t.cpp` | exit 0 | exit 0 |

```
t.cpp: fatal error C1902: Program database manager mismatch; please check your installation
```

The first failing `cl` in a container waits about a minute before C1902 (61 s for `/Zi /FS`, measured once). The `/Zi /MP2` after it fails at once: the whole container run of `cl-fs.cmd` takes 64 s.

Plain `/Zi` doesn't involve `mspdbsrv` (on the host it starts none). `/FS`, and `/MP`, which turns `/FS` on, route PDB writes through it. MSBuild with `UseMultiToolTask=true` adds `/FS` to `/Zi` and `/ZI` compiles (`ForceSynchronousPDBWrites` in `Microsoft.CppCommon.targets`). Such builds fail the same way through our own MXC-based launcher; we didn't re-run them under bare `wxc-exec`.

Policy, saved as `C:\mxc-pipe-repro\policy.json`:

```json
{
  "version": "1.0.0",
  "containment": "process",
  "process": { "timeout": 600000, "inheritDefaultEnv": true,
               "env": ["VCVARS=C:\\Program Files\\Microsoft Visual Studio\\2022\\Community\\VC\\Auxiliary\\Build\\vcvars64.bat"] },
  "filesystem": {
    "readwritePaths": ["C:\\mxc-pipe-repro"],
    "readonlyPaths": ["C:\\Program Files\\Microsoft Visual Studio\\2022\\Community", "C:\\Program Files (x86)\\Windows Kits"]
  },
  "ui": { "disable": false },
  "telemetry": { "enabled": false }
}
```

`ui.disable: false` is required: with `true`, every `cl` in `cl-fs.cmd` (and `powershell.exe` in the full repro) exits with `0xC0000142` (`STATUS_DLL_INIT_FAILED`).

Run, with `cl-fs.cmd` saved next to the policy:

```
cd /d C:\mxc-pipe-repro
<path>\wxc-exec.exe policy.json -- C:\Windows\System32\cmd.exe /c C:\mxc-pipe-repro\cl-fs.cmd

rem The same outside MXC:
set "VCVARS=C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat"
cmd /c C:\mxc-pipe-repro\cl-fs.cmd
```

**Diagnosis**

`mspdbsrv` is MSVC's PDB server. `cl /FS` starts it if none is running (`mspdbsrv.exe -start -spawn`) and sends PDB writes to it over `ncalrpc` (local RPC over ALPC ports). Its endpoint is named `mspdb_<version>_rtl_64_<16 hex digits>`, here `mspdb_14.31.31107.0_rtl_64_0000000000066CAA`. The hex digits match the logon session ID (`TokenStatistics.AuthenticationId`), so host and container processes of one logon look for the same name.

1. Not an access denial. With `captureDenials` in `mode: "allow"` (every access check allowed, and denials logged) and no `mspdbsrv` on the host, `cl /Zi /FS` and `/Zi /MP2` still fail with C1902.
2. The server starts, and its endpoint lands in the container's own namespace. `cl` spawns `mspdbsrv` inside the container; seen from the host, it keeps running after `cl` fails. Started in the container, `mspdbsrv` registers its ALPC port under `\Sessions\1\AppContainerNamedObjects\<container SID>\RPC Control\`, not the global `\RPC Control` (which the container can't list: `STATUS_ACCESS_DENIED`).
3. That endpoint is reachable from inside the container. A plain client (`RpcBindingFromStringBinding("ncalrpc:[mspdb_…]")` + `RpcMgmtIsServerListening`) in the same container gets `RPC_S_OK`, both unauthenticated and with `RpcBindingSetAuthInfoEx(RPC_C_AUTHN_WINNT, RPC_C_AUTHN_LEVEL_PKT_PRIVACY)`. A self-registered test endpoint behaves the same, in-process and from a child process.
4. `cl` gets no call through to it. We read the server's RPC calls-in counter (`RpcMgmtInqStats`) before and after one `cl /Zi /FS` against an already-running server:

   | where server and `cl` run | server calls-in before `cl` | server calls-in after `cl` | `cl /Zi /FS` result |
   | --- | --- | --- | --- |
   | host | 1 | 29 | exit 0 |
   | same MXC container | 1 | 2 | C1902 |

   Each counter read is itself one call, so on the host `cl` made 27 calls and in the container none. (VS 2026: 25 on the host, none in the container.)
5. A host server helps only when MXC allows the connection and the container has no server of its own. `cl-fs.cmd` in the container, with an `mspdbsrv` started on the host (VS 2022; VS 2026 shows the same pattern):

   | servers running | `captureDenials` mode | calls from the container's `cl`: host server / container server | `/Zi /FS` and `/Zi /MP2` result |
   | --- | --- | --- | --- |
   | host only | `block` | 0 / none running | C1902; no server started in the container |
   | host only | `allow` | 81 (27 for `/Zi /FS`, 54 for `/Zi /MP2`) / none running | exit 0, served by the host's server |
   | host and container | `allow` | 0 / 0 | C1902 (`/Zi /FS` only; via `cl-fs-log.cmd`) |

6. `captureDenials` logs none of it. In step 5, switching `block` to `allow` flips the outcome, yet none of the denial logs (40 to 163 entries each, over both MSVC versions) names an RPC, ALPC, pipe or `mspdb` object. So `allow` mode lifts the ALPC check without recording it.

What this suggests (inferred, not traced):
- `cl`'s endpoint lookup behaves like the generic client's: the container's own endpoint when there is one, else the global one, which the container may connect to only in `allow` mode.
- What fails is the exchange between `cl` (`mspdb140.dll`) and an `mspdbsrv` running inside the container. The server's calls-in counter doesn't move, while a generic client with NTLM packet-privacy authentication gets through. So the failure is in something `mspdb140.dll` or `mspdbsrv.exe` add on top of plain `ncalrpc`.
- Candidates, from imports only: `mspdbsrv.exe` imports `RpcImpersonateClient`, `RpcBindingInqAuthClientW`, `OpenThreadToken`, `GetTokenInformation` and `EqualSid`, so it likely compares the caller's identity with its own. `mspdb140.dll` imports `RpcBindingSetAuthInfoExW`, `GetTokenInformation` and `LookupAccountSidW`.

Not tested: a plain AppContainer without MXC. That would tell whether MXC is involved at all, or whether any AppContainer breaks `mspdbsrv` this way.

**Workarounds**
- Use `/Z7` instead of `/Zi`: debug info goes into each `.obj`, no PDB server is involved, and the linker still writes the program's PDB. It works in the container with `/MP2`, and even with `/FS` on the command line (table above).
- MSBuild, without editing projects: `set CL=/MP` and `set _CL_=/Z7`. `_CL_` is appended after the command line, so it overrides the project's `/Zi` ([CL environment variables](https://learn.microsoft.com/en-us/cpp/build/reference/cl-environment-variables)); each override prints warning D9025. Used through our launcher, not re-run under bare `wxc-exec`.
- CMake ≥ 3.25: `CMAKE_MSVC_DEBUG_INFORMATION_FORMAT=Embedded`, with policy CMP0141 set to NEW before the first `project()` ([docs](https://cmake.org/cmake/help/latest/variable/CMAKE_MSVC_DEBUG_INFORMATION_FORMAT.html)).
- Plain `/Zi` without `/FS` and without `/MP` also works, but only while one `cl` at a time writes each PDB.

**Full repro**

Copy the four scripts below to a folder whose path has no spaces, then, in Windows PowerShell 5.1, unelevated:

```
powershell -ExecutionPolicy Bypass -File run.ps1 -WxcExec <path>\wxc-exec.exe -VsRoot "C:\Program Files\Microsoft Visual Studio\2022\Community"
```

It writes policies and per-case outputs to `out\`, takes about 5 minutes, and stops every running `mspdbsrv.exe` on the machine.

<details><summary><code>cl-fs.cmd</code></summary>

```bat
@echo off
rem cl /Zi (cl writes the PDB itself) vs cl /Zi /FS and /Zi /MP2 (PDB writes go through mspdbsrv.exe, which cl
rem spawns), and the /Z7 workaround (debug info in each .obj, no PDB server).
rem Env: VCVARS = path to vcvars64.bat. Work files go to a fresh folder under .\work.
call "%VCVARS%" >nul || (echo vcvars FAIL & exit /b 1)
set CL=
set _CL_=
set W=%~dp0work\%RANDOM%%RANDOM%
mkdir "%W%" && cd /d "%W%" || exit /b 1
echo int add(int a, int b) { return a + b; }> t.cpp
echo int sub(int a, int b) { return a - b; }> u.cpp
cl /nologo /c /Zi /Fdzi.pdb /Fozi.obj t.cpp >nul
echo cl /Zi      exit=%errorlevel%
cl /nologo /c /Zi /FS /Fdfs.pdb /Fofs.obj t.cpp
echo cl /Zi /FS  exit=%errorlevel%
cl /nologo /c /Zi /MP2 /Fdmp.pdb t.cpp u.cpp
echo cl /Zi /MP2 exit=%errorlevel%
cl /nologo /c /Z7 /MP2 t.cpp u.cpp >nul
echo cl /Z7 /MP2 exit=%errorlevel%
cl /nologo /c /Z7 /FS /Foz7fs.obj t.cpp >nul
echo cl /Z7 /FS  exit=%errorlevel%
```

</details>

<details><summary><code>cl-fs-log.cmd</code></summary>

```bat
@echo off
rem Does cl /Zi /FS reach an mspdbsrv already running in the same place (host, or the same container)?
rem Starts mspdbsrv, reads the server's RPC calls-in counter (rpc-probe.ps1 -Mode stats), runs cl /Zi /FS,
rem reads the counter again. A cl that reached the server adds its calls (about 27 for this file on the host).
rem Env: VCVARS = path to vcvars64.bat. Work files go to a fresh folder under .\work.
call "%VCVARS%" >nul || (echo vcvars FAIL & exit /b 1)
set CL=
set _CL_=
set PROBE=powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0rpc-probe.ps1" -Mode stats
set W=%~dp0work\%RANDOM%%RANDOM%
mkdir "%W%" && cd /d "%W%" || exit /b 1
echo int add(int a, int b) { return a + b; }> t.cpp
start "" /b mspdbsrv.exe -start -shutdowntime 30
powershell -NoProfile -Command "Start-Sleep 2"
echo --- before cl
%PROBE%
cl /nologo /c /Zi /FS /Fdfs.pdb /Fofs.obj t.cpp
echo cl /Zi /FS  exit=%errorlevel%
echo --- after cl
%PROBE%
```

</details>

<details><summary><code>rpc-probe.ps1</code></summary>

```powershell
# ncalrpc (local RPC over ALPC) inside a process container: where does a server's endpoint land, and can a
# client reach it?
#   -Mode generic   this process registers an ncalrpc endpoint (dummy interface, RpcServerListen), lists where
#                   the ALPC port appeared, then pings it with RpcMgmtIsServerListening in-process and from a
#                   child process.
#   -Mode mspdbsrv  starts mspdbsrv.exe (-Mspdbsrv <path>), lists the ALPC ports it created, pings each.
#   -Mode client    pings -Endpoint only (used for the child process).
#   -Mode stats     for every listable mspdb_* endpoint, prints the server's calls-in counter (RpcMgmtInqStats).
# Ping = RpcMgmtIsServerListening, unauthenticated and authenticated (NTLM, packet privacy): 0 = server reached and listening; 1715 (RPC_S_NOT_LISTENING) = not reached
# or not listening (the call returns this when no server answers; see the absent-endpoint control).
param([ValidateSet('generic', 'mspdbsrv', 'client', 'stats')][string]$Mode = 'generic', [string]$Endpoint, [string]$Mspdbsrv)

Add-Type @"
using System; using System.Runtime.InteropServices; using System.Collections.Generic;
public static class Rpc {
  [StructLayout(LayoutKind.Sequential)] public struct SYNTAX { public Guid Id; public ushort Major, Minor; }
  [StructLayout(LayoutKind.Sequential)] public struct DISPATCH { public uint Count; public IntPtr Table; public IntPtr Reserved; }
  [StructLayout(LayoutKind.Sequential)] public struct SERVER_IF { public uint Length; public SYNTAX InterfaceId, TransferSyntax;
    public IntPtr DispatchTable; public uint EpCount; public IntPtr Ep, DefaultEpv, InterpreterInfo; public uint Flags; }
  [DllImport("rpcrt4", CharSet=CharSet.Unicode)] static extern int RpcServerUseProtseqEpW(string protseq, uint maxCalls, string ep, IntPtr sd);
  [DllImport("rpcrt4")] static extern int RpcServerRegisterIf2(IntPtr ifSpec, IntPtr mgrType, IntPtr mgrEpv, uint flags, uint maxCalls, uint maxSize, IntPtr cb);
  [DllImport("rpcrt4")] static extern int RpcServerListen(uint minThreads, uint maxCalls, uint dontWait);
  [DllImport("rpcrt4", CharSet=CharSet.Unicode)] static extern int RpcBindingFromStringBindingW(string s, out IntPtr b);
  [DllImport("rpcrt4")] static extern int RpcMgmtIsServerListening(IntPtr b);
  [DllImport("rpcrt4")] static extern int RpcBindingFree(ref IntPtr b);
  [DllImport("rpcrt4")] static extern int RpcMgmtInqStats(IntPtr b, out IntPtr stats);
  [DllImport("rpcrt4")] static extern int RpcMgmtStatsVectorFree(ref IntPtr stats);
  // Server's RPC_C_STATS_CALLS_IN, or "err=<rc>".
  public static string CallsIn(string ep) {
    IntPtr h; int rc = RpcBindingFromStringBindingW("ncalrpc:[" + ep + "]", out h);
    if (rc != 0) return "binding err=" + rc;
    try {
      IntPtr v; rc = RpcMgmtInqStats(h, out v); if (rc != 0) return "err=" + rc;
      uint n = (uint)Marshal.ReadInt32(v, 4); RpcMgmtStatsVectorFree(ref v); return n.ToString();
    } finally { RpcBindingFree(ref h); }
  }
  [DllImport("rpcrt4", CharSet=CharSet.Unicode)] static extern int RpcBindingSetAuthInfoExW(IntPtr b, string spn, uint level, uint svc, IntPtr id, uint authz, IntPtr qos);

  // Returns "useprotseq=<rc> register=<rc> listen=<rc>".
  public static string Serve(string ep) {
    int a = RpcServerUseProtseqEpW("ncalrpc", 1234, ep, IntPtr.Zero);
    var disp = new DISPATCH(); IntPtr pd = Marshal.AllocHGlobal(Marshal.SizeOf(disp)); Marshal.StructureToPtr(disp, pd, false);
    var si = new SERVER_IF(); si.Length = (uint)Marshal.SizeOf(si);
    si.InterfaceId.Id = Guid.NewGuid(); si.InterfaceId.Major = 1;
    si.TransferSyntax.Id = new Guid("8a885d04-1ceb-11c9-9fe8-08002b104860"); si.TransferSyntax.Major = 2;  // NDR 2.0
    si.DispatchTable = pd;
    IntPtr ps = Marshal.AllocHGlobal(Marshal.SizeOf(si)); Marshal.StructureToPtr(si, ps, false);  // leaked on purpose: lives as long as the server
    int b = RpcServerRegisterIf2(ps, IntPtr.Zero, IntPtr.Zero, 0x10 /* ALLOW_CALLBACKS_WITH_NO_AUTH */, 1234, uint.MaxValue, IntPtr.Zero);
    int c = RpcServerListen(1, 1234, 1);
    return "useprotseq=" + a + " register=" + b + " listen=" + c;
  }
  // auth = false: unauthenticated binding. auth = true: RPC_C_AUTHN_WINNT, packet privacy, caller's own identity.
  public static string Ping(string ep, bool auth) {
    IntPtr h; int rc = RpcBindingFromStringBindingW("ncalrpc:[" + ep + "]", out h);
    if (rc != 0) return "binding=" + rc;
    try {
      if (auth) { rc = RpcBindingSetAuthInfoExW(h, null, 6, 10, IntPtr.Zero, 0, IntPtr.Zero); if (rc != 0) return "setauth=" + rc; }
      return RpcMgmtIsServerListening(h).ToString();
    } finally { RpcBindingFree(ref h); }
  }

  [StructLayout(LayoutKind.Sequential)] struct US { public ushort Len, Max; public IntPtr Buf; }
  [StructLayout(LayoutKind.Sequential)] struct OA { public int Length; public IntPtr Root, Name; public uint Attr; public IntPtr SD, SQ; }
  [DllImport("ntdll")] static extern int NtOpenDirectoryObject(out IntPtr h, uint acc, ref OA oa);
  [DllImport("ntdll")] static extern int NtQueryDirectoryObject(IntPtr h, IntPtr buf, int len, bool single, bool restart, ref uint ctx, out uint ret);
  [DllImport("ntdll")] static extern int NtClose(IntPtr h);
  // Names in an object-manager directory; status = NTSTATUS of the open.
  public static List<string> List(string path, out int status) {
    var r = new List<string>(); var us = new US(); us.Len = (ushort)(path.Length * 2); us.Max = (ushort)(us.Len + 2);
    us.Buf = Marshal.StringToHGlobalUni(path); IntPtr pus = Marshal.AllocHGlobal(Marshal.SizeOf(us)); Marshal.StructureToPtr(us, pus, false);
    var oa = new OA(); oa.Length = Marshal.SizeOf(oa); oa.Name = pus; oa.Attr = 0x40; IntPtr h;
    status = NtOpenDirectoryObject(out h, 1, ref oa);  // DIRECTORY_QUERY
    if (status != 0) return r;
    IntPtr buf = Marshal.AllocHGlobal(65536); uint ctx = 0, ret;
    while (NtQueryDirectoryObject(h, buf, 65536, true, false, ref ctx, out ret) == 0)
      r.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(buf, IntPtr.Size), Marshal.ReadInt16(buf) / 2));
    NtClose(h); return r;
  }
}
"@

# Candidate "RPC Control" folders: the global one, and each AppContainer's own in this session.
function Get-RpcDirs {
  $ac = "\Sessions\$((Get-Process -Id $PID).SessionId)\AppContainerNamedObjects"
  $st = 0; $sids = [Rpc]::List($ac, [ref]$st)
  @('\RPC Control') + ($sids | ForEach-Object { "$ac\$_\RPC Control" })
}
function Get-Snapshot($dirs) {
  $snap = @{}
  foreach ($d in $dirs) { $st = 0; $snap[$d] = [Rpc]::List($d, [ref]$st); $snap["$d|status"] = '0x{0:x}' -f $st }
  $snap
}
function Show-New($dirs, $before, [scriptblock]$filter) {
  # Prints the global folder, a count of the per-AppContainer folders, and only the folders that gained an entry.
  $after = Get-Snapshot $dirs; $found = @()
  $ac = $dirs | Select-Object -Skip 1
  "DIR \RPC Control  open=$($after['\RPC Control|status'])"
  "AppContainer RPC Control folders in this session: $($ac.Count), openable from here: $(@($ac | Where-Object { $after["$_|status"] -eq '0x0' }).Count)"
  foreach ($d in $dirs) {
    $new = @($after[$d] | Where-Object { $before[$d] -notcontains $_ -and (& $filter $_) })
    if ($new) { "NEW in $d"; $new | ForEach-Object { "  $_" }; $found += $new }
  }
  if (-not $found) { "NEW: none found in any listable folder" }
  $script:newNames = $found | Select-Object -Unique
}

switch ($Mode) {
  'stats' {
    $names = foreach ($d in Get-RpcDirs) { $st = 0; [Rpc]::List($d, [ref]$st) | Where-Object { $_ -like 'mspdb_*' } }
    if (-not $names) { "stats: no mspdb_* endpoint listable from here" }
    foreach ($n in $names | Select-Object -Unique) { "stats $n calls-in=$([Rpc]::CallsIn($n))" }
  }
  'client' { "child ping $Endpoint -> $([Rpc]::Ping($Endpoint, $false)); authenticated -> $([Rpc]::Ping($Endpoint, $true))" }
  'generic' {
    $ep = 'mxcrepro-rpc-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
    $dirs = Get-RpcDirs; $before = Get-Snapshot $dirs
    "server $ep -> $([Rpc]::Serve($ep))"
    Show-New $dirs $before { param($n) $n -eq $ep }
    "in-process ping $ep -> $([Rpc]::Ping($ep, $false)); authenticated -> $([Rpc]::Ping($ep, $true))"
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -Mode client -Endpoint $ep
    "absent ping mxcrepro-rpc-absent -> $([Rpc]::Ping('mxcrepro-rpc-absent', $false))"
  }
  'mspdbsrv' {
    $dirs = Get-RpcDirs; $before = Get-Snapshot $dirs
    $srv = Start-Process -FilePath $Mspdbsrv -ArgumentList '-start', '-shutdowntime', '30' -PassThru -WindowStyle Hidden
    Start-Sleep 3
    "mspdbsrv running=$(-not $srv.HasExited)"
    Show-New $dirs $before { param($n) $n -like 'mspdb*' }
    foreach ($n in $script:newNames) { "ping $n -> $([Rpc]::Ping($n, $false)); authenticated -> $([Rpc]::Ping($n, $true))" }
    if (-not $srv.HasExited) { Stop-Process -Id $srv.Id -Force }
  }
}
```

</details>

<details><summary><code>run.ps1</code></summary>

```powershell
# Runs the mxc#1732 cases (cl /Zi /FS, mspdbsrv, generic ncalrpc) on the host and inside an MXC process container;
# writes policies and outputs to .\out\.
# Usage (Windows PowerShell 5.1, not elevated), from a folder whose path has no spaces, e.g. C:\mxc-pipe-repro:
#   powershell -ExecutionPolicy Bypass -File run.ps1 -WxcExec <path>\wxc-exec.exe -VsRoot <VS install dir>
# Stops every running mspdbsrv.exe on the machine (don't run it during a build). Takes about 10 min: each cl that
# fails with C1902 waits about a minute first.
param(
  [Parameter(Mandatory)][string]$WxcExec,
  [Parameter(Mandatory)][string]$VsRoot
)
# No ErrorActionPreference=Stop: wxc-exec writes to stderr, which PowerShell 5.1 would turn into a terminating error.
$root = $PSScriptRoot
if ($root -match '\s') { throw "Move this folder to a path without spaces (wxc-exec command lines are not quoted here)." }
$out = Join-Path $root 'out'
New-Item -ItemType Directory -Force $out, "$root\work" | Out-Null
$ps = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"

# --- policies -------------------------------------------------------------------------------------------
function New-Policy([string]$name, [hashtable]$extraFs = @{}, [hashtable]$pc = $null, [string[]]$envVars = @()) {
  $p = [ordered]@{
    version     = '1.0.0'
    containment = 'process'
    process     = [ordered]@{ timeout = 600000; inheritDefaultEnv = $true; env = $envVars }
    filesystem  = [ordered]@{ readwritePaths = @($root) } + $extraFs
    ui          = @{ disable = $false }  # without it powershell.exe exits with STATUS_DLL_INIT_FAILED (0xC0000142)
    telemetry   = @{ enabled = $false }
  }
  if ($pc) { $p.processContainer = $pc }
  $path = Join-Path $out "policy-$name.json"
  $p | ConvertTo-Json -Depth 6 | Set-Content -Encoding ASCII $path
  $path
}
$polMin = New-Policy 'min'
$env:VCVARS = Join-Path $VsRoot 'VC\Auxiliary\Build\vcvars64.bat'  # for the host runs of cl-fs.cmd
$msvcFs = @{ readonlyPaths = @($VsRoot, "${env:ProgramFiles(x86)}\Windows Kits") }
$polMsvc = New-Policy 'msvc' -extraFs $msvcFs -envVars @("VCVARS=$env:VCVARS")
# captureDenials policies: one per run, so each run's denial log has its own name (MXC appends <pid>_<id> to it).
function New-DenialPolicy([string]$mode, [string]$run) {
  New-Policy "msvc-$run" -extraFs $msvcFs -envVars @("VCVARS=$env:VCVARS") `
    -pc @{ captureDenials = @{ mode = $mode; outputPath = "$out\denials-$run.json" } }
}
# Summary of a run's denial log: total entries, and entries naming RPC, ALPC, a pipe or mspdb.
function Get-DenialSummary([string]$run) {
  $f = Get-ChildItem "$out\denials-$run.*.json" -Exclude '*.verbose.json' | Select-Object -Last 1
  if (-not $f) { return "denial log $run missing" }
  $d = (Get-Content -Raw $f.FullName | ConvertFrom-Json).denials
  "denial log $run`: $(@($d).Count) entries, $(@($d | Where-Object { $_.resource -match 'rpc|alpc|pipe|mspdb' }).Count) naming RPC/ALPC/pipe/mspdb"
}

# --- runner ---------------------------------------------------------------------------------------------
function Stop-PdbSrv { Get-Process mspdbsrv -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 1 }
# -FreshPdbSrv: stop every mspdbsrv before the host run and before the container run.
function Invoke-Case([string]$label, [string]$policy, [string[]]$cmd, [switch]$ContainerOnly, [switch]$FreshPdbSrv) {
  $file = Join-Path $out "$label.txt"
  $lines = @("### $label")
  if (-not $ContainerOnly) {
    if ($FreshPdbSrv) { Stop-PdbSrv }
    $lines += '### host'
    $lines += (& $cmd[0] $cmd[1..($cmd.Count - 1)] 2>&1 | ForEach-Object { "$_" })
  }
  if ($FreshPdbSrv) { Stop-PdbSrv }
  $lines += "### container ($(Split-Path -Leaf $policy))"
  $lines += (& $WxcExec $policy -- @cmd 2>&1 | ForEach-Object { "$_" })
  $lines += "### wxc-exec exit=$LASTEXITCODE"
  $lines | Set-Content -Encoding UTF8 $file
  $lines
  ''
}
function PsFile([string]$script) { @($ps, '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $root $script)) }

"wxc-exec $((Get-Item $WxcExec).VersionInfo.ProductVersion); Windows build $([Environment]::OSVersion.Version.Build).$((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').UBR)"
''

# 1. Generic ncalrpc server + client.
Invoke-Case 'rpc-generic' $polMin (PsFile 'rpc-probe.ps1')

# 2. cl /Zi /FS, /Zi /MP2, the /Z7 workaround, and mspdbsrv's endpoint.
$mspdbsrv = Get-ChildItem "$VsRoot\VC\Tools\MSVC\*\bin\Hostx64\x64\mspdbsrv.exe" | Select-Object -Last 1 -ExpandProperty FullName
$clFs = @("$env:SystemRoot\System32\cmd.exe", '/c', (Join-Path $root 'cl-fs.cmd'))
Invoke-Case 'cl-fs' $polMsvc $clFs -FreshPdbSrv
Invoke-Case 'rpc-mspdbsrv' $polMsvc ((PsFile 'rpc-probe.ps1') + @('-Mode', 'mspdbsrv', '-Mspdbsrv', $mspdbsrv)) -ContainerOnly -FreshPdbSrv

# 3. Does cl reach an mspdbsrv running next to it? Server call counter before/after cl.
Invoke-Case 'cl-fs-log' $polMsvc @("$env:SystemRoot\System32\cmd.exe", '/c', (Join-Path $root 'cl-fs-log.cmd')) -FreshPdbSrv

# 4. captureDenials, with and without a host mspdbsrv: does the container's cl use the host's?
function Get-Stats { & $ps -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'rpc-probe.ps1') -Mode stats | Where-Object { $_ -like 'stats*' } }
function Get-FsResult($r) { ($r | Select-String 'cl /Zi /(FS |MP2) exit=|C1902' | ForEach-Object Line) -join ' / ' }
function Start-HostPdbSrv { Start-Process $mspdbsrv -ArgumentList '-start', '-shutdowntime', '300' -PassThru -WindowStyle Hidden; Start-Sleep 2 }
$lines = @('### cl-fs-hostserver')
Stop-PdbSrv
$r = & $WxcExec (New-DenialPolicy 'allow' 'allow-noserver') -- @clFs 2>&1 | ForEach-Object { "$_" }
$lines += "### no host mspdbsrv running; container (allow): $(Get-FsResult $r)"
$lines += "### $(Get-DenialSummary 'allow-noserver')"
Stop-PdbSrv
$srv = Start-HostPdbSrv
$lines += '### host mspdbsrv started; cl-fs.cmd runs in the container under captureDenials block, then allow'
$lines += "### host: server counter before: $(Get-Stats)"
foreach ($mode in 'block', 'allow') {
  $r = & $WxcExec (New-DenialPolicy $mode "$mode-hostserver") -- @clFs 2>&1 | ForEach-Object { "$_" }
  $lines += "### container ($mode): $(Get-FsResult $r)"
  $lines += "### host: server counter after the $mode run: $(Get-Stats); mspdbsrv processes on the machine: $(@(Get-Process mspdbsrv -ErrorAction SilentlyContinue).Count)"
  $lines += "### $(Get-DenialSummary "$mode-hostserver")"
}
Stop-Process -Id $srv.Id -Force
$lines | Set-Content -Encoding UTF8 "$out\cl-fs-hostserver.txt"; $lines; ''

# 5. Both a host mspdbsrv and one in the container, captureDenials allow: which one does the container's cl call?
#    cl-fs-log.cmd starts the container's server and reads its counter; the host's counter is read from here.
Stop-PdbSrv
$srv = Start-HostPdbSrv
$lines = @('### cl-fs-both', '### host mspdbsrv started; cl-fs-log.cmd runs in the container under captureDenials allow',
  "### host: server counter before: $(Get-Stats)", '### container (allow)')
$lines += (& $WxcExec (New-DenialPolicy 'allow' 'allow-both') -- "$env:SystemRoot\System32\cmd.exe" /c (Join-Path $root 'cl-fs-log.cmd') 2>&1 |
  ForEach-Object { "$_" } | Where-Object { $_ -notmatch '^\{|RemoteException$' })  # drop wxc-exec's JSON status lines and blank stderr
$lines += "### host: server counter after: $(Get-Stats)"
$lines += "### $(Get-DenialSummary 'allow-both')"
Stop-Process -Id $srv.Id -Force
$lines | Set-Content -Encoding UTF8 "$out\cl-fs-both.txt"; $lines; ''
```

</details>

<details><summary>run.ps1 console output (VS 2022)</summary>

```text
wxc-exec 1.2.0+d666552e; Windows build 26300.10248

### rpc-generic
### host
server mxcrepro-rpc-a3316cb8 -> useprotseq=0 register=0 listen=0
DIR \RPC Control  open=0x0
AppContainer RPC Control folders in this session: 16, openable from here: 16
NEW in \RPC Control
  mxcrepro-rpc-a3316cb8
in-process ping mxcrepro-rpc-a3316cb8 -> 0; authenticated -> 0
child ping mxcrepro-rpc-a3316cb8 -> 0; authenticated -> 0
absent ping mxcrepro-rpc-absent -> 1715
### container (policy-min.json)
server mxcrepro-rpc-31b12f9e -> useprotseq=0 register=0 listen=0
DIR \RPC Control  open=0xc0000022
AppContainer RPC Control folders in this session: 17, openable from here: 1
NEW in \Sessions\1\AppContainerNamedObjects\S-1-15-2-4087452822-1904695450-1723714012-2234210787-2652880035-2783863339-3563757487\RPC Control
  mxcrepro-rpc-31b12f9e
in-process ping mxcrepro-rpc-31b12f9e -> 0; authenticated -> 0
child ping mxcrepro-rpc-31b12f9e -> 0; authenticated -> 0
absent ping mxcrepro-rpc-absent -> 1715
### wxc-exec exit=0

### cl-fs
### host
'vswhere.exe' is not recognized as an internal or external command,
operable program or batch file.
cl /Zi      exit=0
t.cpp
cl /Zi /FS  exit=0
t.cpp
u.cpp
cl /Zi /MP2 exit=0
cl /Z7 /MP2 exit=0
cl /Z7 /FS  exit=0
### container (policy-msvc.json)
cl /Zi      exit=0
t.cpp
t.cpp: fatal error C1902: Program database manager mismatch; please check your installation
cl /Zi /FS  exit=2
t.cpp
u.cpp
u.cpp: fatal error C1902: Program database manager mismatch; please check your installation
t.cpp: fatal error C1902: Program database manager mismatch; please check your installation
cl /Zi /MP2 exit=2
cl /Z7 /MP2 exit=0
cl /Z7 /FS  exit=0
### wxc-exec exit=0

### rpc-mspdbsrv
### container (policy-msvc.json)
mspdbsrv running=True
DIR \RPC Control  open=0xc0000022
AppContainer RPC Control folders in this session: 12, openable from here: 1
NEW in \Sessions\1\AppContainerNamedObjects\S-1-15-2-1751178286-2083217342-1549650594-660288632-1080571741-434126987-2007390730\RPC Control
  mspdb_14.31.31107.0_rtl_64_0000000000066CAA
ping mspdb_14.31.31107.0_rtl_64_0000000000066CAA -> 0; authenticated -> 0
### wxc-exec exit=0

### cl-fs-log
### host
'vswhere.exe' is not recognized as an internal or external command,
operable program or batch file.
--- before cl
stats mspdb_14.31.31107.0_rtl_64_0000000000066CAA calls-in=1
t.cpp
cl /Zi /FS  exit=0
--- after cl
stats mspdb_14.31.31107.0_rtl_64_0000000000066CAA calls-in=29
### container (policy-msvc.json)
--- before cl
stats mspdb_14.31.31107.0_rtl_64_0000000000066CAA calls-in=1
t.cpp
t.cpp: fatal error C1902: Program database manager mismatch; please check your installation
cl /Zi /FS  exit=2
--- after cl
stats mspdb_14.31.31107.0_rtl_64_0000000000066CAA calls-in=2
### wxc-exec exit=0

### cl-fs-hostserver
### no host mspdbsrv running; container (allow): t.cpp: fatal error C1902: Program database manager mismatch; please check your installation / cl /Zi /FS  exit=2 / t.cpp: fatal error C1902: Program database manager mismatch; please check your installation / u.cpp: fatal error C1902: Program database manager mismatch; please check your installation / cl /Zi /MP2 exit=2
### denial log allow-noserver: 82 entries, 0 naming RPC/ALPC/pipe/mspdb
### host mspdbsrv started; cl-fs.cmd runs in the container under captureDenials block, then allow
### host: server counter before: stats mspdb_14.31.31107.0_rtl_64_0000000000066CAA calls-in=1
### container (block): t.cpp: fatal error C1902: Program database manager mismatch; please check your installation / cl /Zi /FS  exit=2 / t.cpp: fatal error C1902: Program database manager mismatch; please check your installation / u.cpp: fatal error C1902: Program database manager mismatch; please check your installation / cl /Zi /MP2 exit=2
### host: server counter after the block run: stats mspdb_14.31.31107.0_rtl_64_0000000000066CAA calls-in=2; mspdbsrv processes on the machine: 1
### denial log block-hostserver: 40 entries, 0 naming RPC/ALPC/pipe/mspdb
### container (allow): cl /Zi /FS  exit=0 / cl /Zi /MP2 exit=0
### host: server counter after the allow run: stats mspdb_14.31.31107.0_rtl_64_0000000000066CAA calls-in=84; mspdbsrv processes on the machine: 1
### denial log allow-hostserver: 81 entries, 0 naming RPC/ALPC/pipe/mspdb

### cl-fs-both
### host mspdbsrv started; cl-fs-log.cmd runs in the container under captureDenials allow
### host: server counter before: stats mspdb_14.31.31107.0_rtl_64_0000000000066CAA calls-in=1
### container (allow)
--- before cl
stats mspdb_14.31.31107.0_rtl_64_0000000000066CAA calls-in=1
t.cpp
t.cpp: fatal error C1902: Program database manager mismatch; please check your installation
cl /Zi /FS  exit=2
--- after cl
stats mspdb_14.31.31107.0_rtl_64_0000000000066CAA calls-in=2
### host: server counter after: stats mspdb_14.31.31107.0_rtl_64_0000000000066CAA calls-in=2
### denial log allow-both: 88 entries, 0 naming RPC/ALPC/pipe/mspdb
```

</details>
