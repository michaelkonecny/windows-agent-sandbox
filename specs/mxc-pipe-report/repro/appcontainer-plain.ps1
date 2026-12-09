# Control without MXC: run pipe-win32.ps1 and hostpipe-client.ps1 in a plain AppContainer (CreateAppContainerProfile + CreateProcess
# with SECURITY_CAPABILITIES, no capabilities). Shows whether the WaitNamedPipe behaviour is MXC's or Windows'.
# The child gets the script as -EncodedCommand (it can't read this folder) and writes its output to its own
# AppContainer temp folder, which this script reads back. Deletes the profile at the end.
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class Ac {
  [StructLayout(LayoutKind.Sequential)] struct SECURITY_CAPABILITIES { public IntPtr AppContainerSid, Capabilities; public uint CapabilityCount, Reserved; }
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct STARTUPINFOEX {
    public int cb; public string r, desk, title; public int x, y, xs, ys, xc, yc, fill, flags; public short show, r2; public IntPtr r3, hin, hout, herr; public IntPtr attrs; }
  [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int pid, tid; }
  [DllImport("userenv", CharSet=CharSet.Unicode)] static extern int CreateAppContainerProfile(string name, string display, string desc, IntPtr caps, uint n, out IntPtr sid);
  [DllImport("userenv", CharSet=CharSet.Unicode)] static extern int DeriveAppContainerSidFromAppContainerName(string name, out IntPtr sid);
  [DllImport("userenv", CharSet=CharSet.Unicode)] public static extern int DeleteAppContainerProfile(string name);
  [DllImport("userenv", CharSet=CharSet.Unicode)] static extern int GetAppContainerFolderPath(string sid, out IntPtr path);
  [DllImport("advapi32", CharSet=CharSet.Unicode)] static extern bool ConvertSidToStringSidW(IntPtr sid, out IntPtr s);
  [DllImport("kernel32", SetLastError=true)] static extern bool InitializeProcThreadAttributeList(IntPtr l, int n, int f, ref IntPtr size);
  [DllImport("kernel32", SetLastError=true)] static extern bool UpdateProcThreadAttribute(IntPtr l, uint f, IntPtr attr, IntPtr val, IntPtr size, IntPtr p, IntPtr r);
  [DllImport("kernel32", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool CreateProcessW(string app, System.Text.StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string cwd, ref STARTUPINFOEX si, out PROCESS_INFORMATION pi);
  [DllImport("kernel32")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
  [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);

  // Runs cmd in AppContainer 'name'; returns the container's folder path (…\Packages\<name>\AC).
  public static string Run(string name, string app, string cmd, uint timeoutMs) {
    IntPtr sid; int hr = CreateAppContainerProfile(name, name, name, IntPtr.Zero, 0, out sid);
    if (hr != 0) { hr = DeriveAppContainerSidFromAppContainerName(name, out sid); if (hr != 0) throw new Exception("sid hr=0x" + hr.ToString("x")); }
    var caps = new SECURITY_CAPABILITIES(); caps.AppContainerSid = sid;
    IntPtr pcaps = Marshal.AllocHGlobal(Marshal.SizeOf(caps)); Marshal.StructureToPtr(caps, pcaps, false);
    IntPtr size = IntPtr.Zero; InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
    IntPtr list = Marshal.AllocHGlobal(size);
    if (!InitializeProcThreadAttributeList(list, 1, 0, ref size)) throw new System.ComponentModel.Win32Exception();
    if (!UpdateProcThreadAttribute(list, 0, (IntPtr)0x20009 /* SECURITY_CAPABILITIES */, pcaps, (IntPtr)Marshal.SizeOf(caps), IntPtr.Zero, IntPtr.Zero))
      throw new System.ComponentModel.Win32Exception();
    var si = new STARTUPINFOEX(); si.cb = Marshal.SizeOf(si); si.attrs = list;
    PROCESS_INFORMATION pi;
    if (!CreateProcessW(app, new System.Text.StringBuilder(cmd), IntPtr.Zero, IntPtr.Zero, false, 0x00080000 | 0x08000000 /* EXTENDED_STARTUPINFO | NO_WINDOW */,
                        IntPtr.Zero, Environment.GetFolderPath(Environment.SpecialFolder.System), ref si, out pi))
      throw new System.ComponentModel.Win32Exception();
    WaitForSingleObject(pi.hProcess, timeoutMs); CloseHandle(pi.hThread); CloseHandle(pi.hProcess);
    IntPtr ssid; ConvertSidToStringSidW(sid, out ssid); IntPtr path;
    hr = GetAppContainerFolderPath(Marshal.PtrToStringUni(ssid), out path); if (hr != 0) throw new Exception("folder hr=0x" + hr.ToString("x"));
    return Marshal.PtrToStringUni(path);
  }
}
"@
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class HostPipe {
  [StructLayout(LayoutKind.Sequential)] public struct SA { public int Len; public IntPtr Sd; public int Inherit; }
  [DllImport("advapi32", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string s, uint rev, out IntPtr sd, IntPtr size);
  [DllImport("kernel32", SetLastError=true, CharSet=CharSet.Unicode)] static extern IntPtr CreateNamedPipeW(string n, uint om, uint pm, uint max, uint ob, uint ib, uint to, ref SA sa);
  [DllImport("kernel32", SetLastError=true, CharSet=CharSet.Unicode)] public static extern IntPtr CreateFileW(string n, uint acc, uint share, IntPtr sa, uint disp, uint flags, IntPtr t);
  [DllImport("kernel32")] public static extern bool CloseHandle(IntPtr h);
  public static IntPtr Create(string name, string sddl) {
    IntPtr sd; if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out sd, IntPtr.Zero)) throw new System.ComponentModel.Win32Exception();
    var sa = new SA(); sa.Len = Marshal.SizeOf(sa); sa.Sd = sd;
    IntPtr h = CreateNamedPipeW(@"\\.\pipe\" + name, 0x40000003, 0, 1, 4096, 4096, 0, ref sa);
    if (h == new IntPtr(-1)) throw new System.ComponentModel.Win32Exception();
    return h;
  }
}
"@
$ps = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"

# Runs a probe script (with arguments) in a fresh plain AppContainer; prints what it wrote.
function Invoke-InAppContainer([string]$script, [string]$argText) {
  $name = 'mxcrepro.plain.' + [guid]::NewGuid().ToString('N').Substring(0, 8)
  $probe = Get-Content -Raw (Join-Path $PSScriptRoot $script)
  $wrapped = "& { $probe } $argText *>&1 | Out-File -Encoding utf8 ([IO.Path]::Combine([IO.Path]::GetTempPath(), 'out.txt'))"
  $enc = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($wrapped))
  try {
    $folder = [Ac]::Run($name, $ps, "`"$ps`" -NoProfile -NonInteractive -EncodedCommand $enc", 60000)
    $outFile = Join-Path $folder 'Temp\out.txt'
    if (Test-Path $outFile) { Get-Content $outFile } else { "no output at <AC folder>\Temp\out.txt" }
  } finally { [void][Ac]::DeleteAppContainerProfile($name) }
}

"### plain AppContainer: pipe-win32.ps1"
Invoke-InAppContainer 'pipe-win32.ps1' ''

"### plain AppContainer: hostpipe-client.ps1 (host pipes as in run.ps1; no wait demo)"
$user = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$lowIL = 'S:(ML;;NW;;;LW)'
$id = [guid]::NewGuid().ToString('N').Substring(0, 8)
$held = @(
  [HostPipe]::Create("mxcrepro-host-deny-$id", "D:P(A;;GA;;;SY)(A;;GA;;;$user)$lowIL")
  [HostPipe]::Create("mxcrepro-host-ac-$id", "D:P(A;;GA;;;SY)(A;;GA;;;$user)(A;;GRGW;;;AC)$lowIL")
  [HostPipe]::Create("mxcrepro-host-busy-$id", "D:P(A;;GA;;;SY)(A;;GA;;;$user)$lowIL")
)
$held += [HostPipe]::CreateFileW("\\.\pipe\mxcrepro-host-busy-$id", [uint32]3221225472, 0, [IntPtr]::Zero, 3, 0, [IntPtr]::Zero)
try { Invoke-InAppContainer 'hostpipe-client.ps1' "-Id $id" }
finally { $held | ForEach-Object { [void][HostPipe]::CloseHandle($_) } }
