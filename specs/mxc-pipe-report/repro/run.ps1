# Runs every case on the host and inside an MXC process container; writes policies and outputs to .\out\.
# Usage (Windows PowerShell 5.1, not elevated), from a folder whose path has no spaces, e.g. C:\mxc-pipe-repro:
#   powershell -ExecutionPolicy Bypass -File run.ps1 -WxcExec <path>\wxc-exec.exe [-VsRoot <VS install dir>]
# -VsRoot enables the MSVC cases (cl /FS, mspdbsrv); omit it to run the pipe and generic RPC cases only.
# The MSVC cases stop every running mspdbsrv.exe on the machine (don't run them during a build).
param(
  [Parameter(Mandatory)][string]$WxcExec,
  [string]$VsRoot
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
    process     = [ordered]@{ timeout = 120000; inheritDefaultEnv = $true; env = $envVars }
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
$polAllow = New-Policy 'min-allow' -pc @{ captureDenials = @{ mode = 'allow'; outputPath = "$out\denials-allow.json" } }
if ($VsRoot) {
  $env:VCVARS = Join-Path $VsRoot 'VC\Auxiliary\Build\vcvars64.bat'  # for the host runs of cl-fs.cmd
  $polMsvc = New-Policy 'msvc' -extraFs @{ readonlyPaths = @($VsRoot, "${env:ProgramFiles(x86)}\Windows Kits") } -envVars @("VCVARS=$env:VCVARS") `
    -pc @{ filesystem = @{ enumeratePaths = @('C:\') } }  # cmd and vcvars need to list ancestors
  $msvcPc = { param($mode) @{ filesystem = @{ enumeratePaths = @('C:\') }; captureDenials = @{ mode = $mode; outputPath = "$out\denials-msvc-$mode.json" } } }
  $polMsvcBlock = New-Policy 'msvc-block' -extraFs @{ readonlyPaths = @($VsRoot, "${env:ProgramFiles(x86)}\Windows Kits") } -envVars @("VCVARS=$env:VCVARS") -pc (& $msvcPc 'block')
  $polMsvcAllow = New-Policy 'msvc-allow' -extraFs @{ readonlyPaths = @($VsRoot, "${env:ProgramFiles(x86)}\Windows Kits") } -envVars @("VCVARS=$env:VCVARS") -pc (& $msvcPc 'allow')
}

# --- runner ---------------------------------------------------------------------------------------------
function Invoke-Case([string]$label, [string]$policy, [string[]]$cmd, [switch]$ContainerOnly) {
  $file = Join-Path $out "$label.txt"
  $lines = @("### $label")
  if (-not $ContainerOnly) {
    $lines += '### host'
    $lines += (& $cmd[0] $cmd[1..($cmd.Count - 1)] 2>&1 | ForEach-Object { "$_" })
  }
  if ($policy) {
    $lines += "### container ($(Split-Path -Leaf $policy))"
    $lines += (& $WxcExec $policy -- @cmd 2>&1 | ForEach-Object { "$_" })
    $lines += "### wxc-exec exit=$LASTEXITCODE"
  }
  $lines | Set-Content -Encoding UTF8 $file
  $lines
  ''
}
function PsFile([string]$script) { @($ps, '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $root $script)) }

"wxc-exec $((Get-Item $WxcExec).VersionInfo.ProductVersion); Windows build $([Environment]::OSVersion.Version.Build).$((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').UBR)"
''

# 1. Headline: WaitNamedPipe vs CreateFile on a pipe the same process created.
Invoke-Case 'pipe-win32' $polMin (PsFile 'pipe-win32.ps1')
# 1a. The .NET Framework pipe client (MSBuild.exe's) against the same kind of pipe.
Invoke-Case 'pipe-dotnet' $polMin (PsFile 'pipe-dotnet.ps1')
# 1a'. Same script on modern .NET (PowerShell 7), whose client calls CreateFile first, if installed.
$pwsh = Get-Command pwsh -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if ($pwsh) { Invoke-Case 'pipe-dotnet-core' $polMin @($pwsh, '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $root 'pipe-dotnet.ps1')) }
# 1b. Same, with captureDenials mode "allow" (every otherwise-denied access allowed and logged).
Invoke-Case 'pipe-win32-allow' $polAllow (PsFile 'pipe-win32.ps1') -ContainerOnly

# 2. Cross-boundary: host pipes probed from the container (container side only; host creates the pipes).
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

# 3. Generic ncalrpc server + client.
Invoke-Case 'rpc-generic' $polMin (PsFile 'rpc-probe.ps1')

# 4. MSVC: cl /Zi /FS and mspdbsrv's endpoint.
if ($VsRoot) {
  $mspdbsrv = Get-ChildItem "$VsRoot\VC\Tools\MSVC\*\bin\Hostx64\x64\mspdbsrv.exe" | Select-Object -Last 1 -ExpandProperty FullName
  Invoke-Case 'cl-fs' $polMsvc @("$env:SystemRoot\System32\cmd.exe", '/c', (Join-Path $root 'cl-fs.cmd'))
  Invoke-Case 'rpc-mspdbsrv' $polMsvc ((PsFile 'rpc-probe.ps1') + @('-Mode', 'mspdbsrv', '-Mspdbsrv', $mspdbsrv)) -ContainerOnly

  # 5. Does cl reach an mspdbsrv running next to it? Server call counter before/after cl.
  Get-Process mspdbsrv -ErrorAction SilentlyContinue | Stop-Process -Force  # host server from step 4's host run
  Invoke-Case 'cl-fs-log' $polMsvc @("$env:SystemRoot\System32\cmd.exe", '/c', (Join-Path $root 'cl-fs-log.cmd'))

  # 6. captureDenials allow without, then with, a host mspdbsrv running: does the container's cl use the host's?
  function Get-Stats { & $ps -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'rpc-probe.ps1') -Mode stats | Where-Object { $_ -like 'stats*' } }
  Get-Process mspdbsrv -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 1
  $r = & $WxcExec $polMsvcAllow -- "$env:SystemRoot\System32\cmd.exe" /c (Join-Path $root 'cl-fs.cmd') 2>&1 | ForEach-Object { "$_" }
  $lines = @('### cl-fs-hostserver',
    "### no host mspdbsrv running; container (allow): " + (($r | Select-String 'Z[i] /FS  exit=|C1902' | ForEach-Object Line) -join ' / '))
  Get-Process mspdbsrv -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 1
  $srv = Start-Process $mspdbsrv -ArgumentList '-start', '-shutdowntime', '300' -PassThru -WindowStyle Hidden; Start-Sleep 2
  $lines += '### host mspdbsrv started; cl-fs.cmd runs in the container under captureDenials block, then allow'
  $lines += "### host: server counter before: $(Get-Stats)"
  foreach ($p in @(@('block', $polMsvcBlock), @('allow', $polMsvcAllow))) {
    $r = & $WxcExec $p[1] -- "$env:SystemRoot\System32\cmd.exe" /c (Join-Path $root 'cl-fs.cmd') 2>&1 | ForEach-Object { "$_" }
    $lines += "### container ($($p[0])): " + (($r | Select-String 'Z[i] /FS  exit=|C1902' | ForEach-Object Line) -join ' / ')
    $lines += "### host: server counter after the $($p[0]) run: $(Get-Stats); mspdbsrv processes on the machine: $(@(Get-Process mspdbsrv -ErrorAction SilentlyContinue).Count)"
  }
  Stop-Process -Id $srv.Id -Force
  $lines | Set-Content -Encoding UTF8 "$out\cl-fs-hostserver.txt"; $lines; ''
}
