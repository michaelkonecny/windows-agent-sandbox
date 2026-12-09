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

[void][IO.Directory]::CreateDirectory([IO.Path]::GetTempPath())  # AppContainer temp dir, for Add-Type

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
