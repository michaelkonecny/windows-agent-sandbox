# Raw Win32: create a named pipe, then WaitNamedPipe and CreateFile on the same name, from one process.
# Run for a plain name and for a LOCAL\ name. Prints the error code of each call and the kernel object name
# of each handle (NtQueryObject), which shows where the name actually resolved. For the plain name, also
# searches the pipe file system for it by name.
# Works on the host and inside an MXC process container (Windows PowerShell 5.1, no other dependencies).

# Add-Type compiles C# under %TEMP%. In a process container TEMP is the AppContainer temp dir, which MXC does
# not create; create it first.
[void][IO.Directory]::CreateDirectory([IO.Path]::GetTempPath())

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
function Test-Name([string]$name) {
  $full = "\\.\pipe\$name"
  # A new pipe instance accepts a client before ConnectNamedPipe is called, so no server thread is needed.
  $err = 0; $s = [P]::Create($full, [ref]$err)
  if ($err) { "$name  CreateNamedPipe  FAIL err=$err"; return }
  "$name  CreateNamedPipe  OK   object=$([P]::ObjName($s))"
  $e = [P]::Wait($full, 1000)
  "$name  WaitNamedPipe    $(if ($e) { "FAIL err=$e" } else { 'OK' })"
  $obj = $null; $e = [P]::Open($full, [ref]$obj)
  "$name  CreateFile       $(if ($e) { "FAIL err=$e" } else { "OK   object=$obj" })"
  if ($name -notmatch '\\') {
    # Search by name, as VS ServiceHub's client does: Directory.GetFiles(@"\\.\pipe\", name). Then where the pipe
    # shows up in the full listing.
    $n = try { @([IO.Directory]::GetFiles('\\.\pipe\', $name)).Count } catch { "error $($_.Exception.GetType().Name)" }
    "$name  GetFiles(name)   found $n"
    $hits = @([IO.Directory]::GetFiles('\\.\pipe\') | ForEach-Object { $_.Substring(9) } | Where-Object { $_ -eq $name -or $_.EndsWith("\$name") })
    "$name  GetFiles(all)    listed as: $(if ($hits) { $hits -join ', ' } else { '(none)' })"
  }
  [void][P]::CloseHandle($s)
}

$id = [guid]::NewGuid().ToString('N').Substring(0, 8)
Test-Name "mxcrepro-$id"
Test-Name "LOCAL\mxcrepro-$id"
