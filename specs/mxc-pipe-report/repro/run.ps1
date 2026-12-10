# Runs the host-pipe case: host pipes probed from inside an MXC process container; writes policies and outputs to .\out\.
# The mxc#1706 pipe cases moved to specs/workarounds/wait-named-pipe/github-issue/repro, the mxc#1732 RPC and MSVC cases
# to specs/workarounds/intel-z7/github-issue/repro.
# Usage (Windows PowerShell 5.1, not elevated), from a folder whose path has no spaces, e.g. C:\mxc-pipe-repro:
#   powershell -ExecutionPolicy Bypass -File run.ps1 -WxcExec <path>\wxc-exec.exe
param(
  [Parameter(Mandatory)][string]$WxcExec
)
# No ErrorActionPreference=Stop: wxc-exec writes to stderr, which PowerShell 5.1 would turn into a terminating error.
$root = $PSScriptRoot
if ($root -match '\s') { throw "Move this folder to a path without spaces (wxc-exec command lines are not quoted here)." }
$out = Join-Path $root 'out'
New-Item -ItemType Directory -Force $out, "$root\work" | Out-Null
$ps = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"

# --- policies -------------------------------------------------------------------------------------------
function New-Policy([string]$name) {
  $p = [ordered]@{
    version     = '1.0.0'
    containment = 'process'
    process     = [ordered]@{ timeout = 120000; inheritDefaultEnv = $true; env = @() }
    filesystem  = [ordered]@{ readwritePaths = @($root) }
    ui          = @{ disable = $false }  # without it powershell.exe exits with STATUS_DLL_INIT_FAILED (0xC0000142)
    telemetry   = @{ enabled = $false }
  }
  $path = Join-Path $out "policy-$name.json"
  $p | ConvertTo-Json -Depth 6 | Set-Content -Encoding ASCII $path
  $path
}
$polMin = New-Policy 'min'

# --- runner ---------------------------------------------------------------------------------------------
function PsFile([string]$script) { @($ps, '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $root $script)) }

"wxc-exec $((Get-Item $WxcExec).VersionInfo.ProductVersion); Windows build $([Environment]::OSVersion.Version.Build).$((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').UBR)"
''

# Cross-boundary: host pipes probed from the container (container side only; host creates the pipes).
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class HostPipe {
  [StructLayout(LayoutKind.Sequential)] public struct SA { public int Len; public IntPtr Sd; public int Inherit; }
  [DllImport("advapi32", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string s, uint rev, out IntPtr sd, IntPtr size);
  [DllImport("kernel32", SetLastError=true, CharSet=CharSet.Unicode)] static extern IntPtr CreateNamedPipeW(string n, uint om, uint pm, uint max, uint ob, uint ib, uint to, ref SA sa);
  [DllImport("kernel32", SetLastError=true, CharSet=CharSet.Unicode)] public static extern IntPtr CreateFileW(string n, uint acc, uint share, IntPtr sa, uint disp, uint flags, IntPtr t);
  [DllImport("kernel32")] public static extern bool CloseHandle(IntPtr h);
  public static IntPtr Create(string name, string sddl, uint maxInstances) {
    IntPtr sd; if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out sd, IntPtr.Zero)) throw new System.ComponentModel.Win32Exception();
    var sa = new SA(); sa.Len = Marshal.SizeOf(sa); sa.Sd = sd;
    IntPtr h = CreateNamedPipeW(@"\\.\pipe\" + name, 0x40000003, 0, maxInstances, 4096, 4096, 0, ref sa);
    if (h == new IntPtr(-1)) throw new System.ComponentModel.Win32Exception();
    return h;
  }
  // Once the marker file appears, wait delayMs, then add a free instance of the pipe (on a plain thread,
  // so no PowerShell runspace is involved while wxc-exec runs).
  public static IntPtr Extra = IntPtr.Zero;
  public static void AddInstanceAfter(string marker, int delayMs, string name, string sddl) {
    var t = new System.Threading.Thread(() => {
      for (int i = 0; i < 1200 && !System.IO.File.Exists(marker); i++) System.Threading.Thread.Sleep(100);
      System.Threading.Thread.Sleep(delayMs);
      Extra = Create(name, sddl, 2);
    });
    t.IsBackground = true; t.Start();
  }
}
"@
$user = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$lowIL = 'S:(ML;;NW;;;LW)'  # AppContainers run at low integrity; without this label they can't open for write
$id = [guid]::NewGuid().ToString('N').Substring(0, 8)
$sddlUser = "D:P(A;;GA;;;SY)(A;;GA;;;$user)$lowIL"
$held = @(
  [HostPipe]::Create("mxcrepro-host-deny-$id", $sddlUser, 1)
  [HostPipe]::Create("mxcrepro-host-ac-$id", "D:P(A;;GA;;;SY)(A;;GA;;;$user)(A;;GRGW;;;AC)$lowIL", 1)
  [HostPipe]::Create("mxcrepro-host-busy-$id", $sddlUser, 2)
)
$held += [HostPipe]::CreateFileW("\\.\pipe\mxcrepro-host-busy-$id", [uint32]3221225472, 0, [IntPtr]::Zero, 3, 0, [IntPtr]::Zero)  # take the only instance
$marker = "$root\work\wait-$id"
[HostPipe]::AddInstanceAfter($marker, 1000, "mxcrepro-host-busy-$id", $sddlUser)
$hostList = [IO.Directory]::GetFiles('\\.\pipe\') | ForEach-Object { $_.Substring(9) }
$lines = @('### hostpipe', "### host: created deny, ac, busy (its one instance taken by a host client); absent not created",
  "### host: adds a free instance of busy 1000 ms after the container writes work\wait-$id",
  "### host: listing \\.\pipe\ gives $($hostList.Count) pipes; mxcrepro-host-* seen: $(@($hostList | Where-Object { $_ -like "mxcrepro-host-*-$id" }).Count)",
  '### container (policy-min.json)')
$lines += (& $WxcExec $polMin -- @(PsFile 'hostpipe-client.ps1') -Id $id -MarkerDir "$root\work" 2>&1 | ForEach-Object { "$_" })
$lines += "### wxc-exec exit=$LASTEXITCODE"
$held + [HostPipe]::Extra | Where-Object { $_ -ne [IntPtr]::Zero } | ForEach-Object { [void][HostPipe]::CloseHandle($_) }
Remove-Item -ErrorAction SilentlyContinue $marker
$lines | Set-Content -Encoding UTF8 "$out\hostpipe.txt"; $lines; ''
