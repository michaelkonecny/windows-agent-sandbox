# Container side of the cross-boundary check. The host (run.ps1) has created these pipes before launch:
#   mxcrepro-host-deny-<Id>   DACL: SYSTEM + host user only (no AppContainer access)
#   mxcrepro-host-ac-<Id>     DACL: SYSTEM + host user + ALL APPLICATION PACKAGES, low-IL write label
#   mxcrepro-host-busy-<Id>   like deny, max 2 instances; the 1st is taken by a host client, the host adds the
#                             2nd 1000 ms after this script writes <MarkerDir>\wait-<Id>
#   mxcrepro-host-absent-<Id> never created (control)
# For each name: WaitNamedPipe and CreateFile from inside the container, plus a listing of \\.\pipe\.
# Then the container creates its own pipes with the same names and opens them again, to see which one wins.
param([Parameter(Mandatory)][string]$Id, [string]$MarkerDir)  # no -MarkerDir: skip the wait demo

[void][IO.Directory]::CreateDirectory([IO.Path]::GetTempPath())  # AppContainer temp dir, for Add-Type

Add-Type @"
using System; using System.Runtime.InteropServices;
public static class P {
  [DllImport("kernel32", SetLastError=true, CharSet=CharSet.Unicode)] public static extern IntPtr CreateNamedPipeW(string n, uint om, uint pm, uint max, uint ob, uint ib, uint to, IntPtr sa);
  [DllImport("kernel32", SetLastError=true, CharSet=CharSet.Unicode)] public static extern bool WaitNamedPipeW(string n, uint to);
  [DllImport("kernel32", SetLastError=true, CharSet=CharSet.Unicode)] public static extern IntPtr CreateFileW(string n, uint acc, uint share, IntPtr sa, uint disp, uint flags, IntPtr t);
  [DllImport("ntdll")] public static extern int NtQueryObject(IntPtr h, int cls, IntPtr buf, int len, out int ret);
  [DllImport("kernel32")] public static extern bool CloseHandle(IntPtr h);
  public static int Wait(string n, uint ms) { return WaitNamedPipeW(n, ms) ? 0 : Marshal.GetLastWin32Error(); }
  public static int Open(string n, out string obj) {
    IntPtr c = CreateFileW(n, 0xC0000000, 0, IntPtr.Zero, 3, 0, IntPtr.Zero);  // GENERIC_READ|WRITE, OPEN_EXISTING
    if (c == new IntPtr(-1)) { obj = null; return Marshal.GetLastWin32Error(); }
    obj = ObjName(c); CloseHandle(c); return 0;
  }
  public static IntPtr Create(string n, out int err) {
    // PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED; byte mode; 1 instance
    IntPtr s = CreateNamedPipeW(n, 0x40000003, 0, 1, 4096, 4096, 0, IntPtr.Zero);
    err = s == new IntPtr(-1) ? Marshal.GetLastWin32Error() : 0; return s;
  }
  public static string ObjName(IntPtr h) {
    IntPtr buf = Marshal.AllocHGlobal(4096); int r;
    try { int st = NtQueryObject(h, 1, buf, 4096, out r); if (st != 0) return "status 0x" + st.ToString("x");
      return Marshal.PtrToStringUni(Marshal.ReadIntPtr(buf, IntPtr.Size), Marshal.ReadInt16(buf) / 2); }
    finally { Marshal.FreeHGlobal(buf); }
  }
}
"@
# Error codes are read inside the C# wrappers: PowerShell overwrites the thread's last error between calls.
function Test-Wait([string]$name, [uint32]$ms) {
  $sw = [Diagnostics.Stopwatch]::StartNew()
  $e = [P]::Wait("\\.\pipe\$name", $ms)
  "$name  WaitNamedPipe($ms ms)  $(if ($e) { "FAIL err=$e" } else { 'OK' })  after $($sw.ElapsedMilliseconds) ms"
}
function Test-Open([string]$name) {
  $obj = $null; $e = [P]::Open("\\.\pipe\$name", [ref]$obj)
  "$name  CreateFile  $(if ($e) { "FAIL err=$e" } else { "OK object=$obj" })"
}

$names = 'deny', 'ac', 'busy', 'absent' | ForEach-Object { "mxcrepro-host-$_-$Id" }

"--- host pipes, seen from the container"
foreach ($n in $names) { Test-Wait $n 500 }
foreach ($n in $names) { Test-Open $n }

if ($MarkerDir) {
  "--- waiting on the busy host pipe; the host adds a free instance 1000 ms after the marker file appears"
  [IO.File]::WriteAllText((Join-Path $MarkerDir "wait-$Id"), '')
  Test-Wait "mxcrepro-host-busy-$Id" 10000
}

"--- listing \\.\pipe\ from the container"
try {
  # Names only for well-known system pipes and ours: other host pipe names can hold user SIDs.
  $all = [IO.Directory]::GetFiles('\\.\pipe\') | ForEach-Object { $_.Substring(9) }
  $known = 'InitShutdown', 'lsass', 'ntsvcs', 'scerpc' | Where-Object { $all -contains $_ }
  $ours = @($all | Where-Object { $_ -like "mxcrepro-host-*-$Id" })
  "listed $($all.Count) pipes; system pipes seen: $($known -join ', '); mxcrepro-host-* seen: $($ours.Count)"
} catch { "listing FAIL $($_.Exception.GetType().Name): $($_.Exception.Message)" }

"--- name collision: container creates pipes with the host pipes' names"
$held = @()
foreach ($n in $names[0], $names[1]) {
  $err = 0; $s = [P]::Create("\\.\pipe\$n", [ref]$err)
  if ($err) { "$n  CreateNamedPipe  FAIL err=$err"; continue }
  "$n  CreateNamedPipe  OK object=$([P]::ObjName($s))"; $held += $s
}
foreach ($n in $names[0], $names[1]) { Test-Wait $n 500; Test-Open $n }
$held | ForEach-Object { [void][P]::CloseHandle($_) }
