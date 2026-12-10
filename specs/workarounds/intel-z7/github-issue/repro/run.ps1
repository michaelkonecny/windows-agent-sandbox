# Runs the mxc#1732 cases (cl /Zi /FS, mspdbsrv, generic ncalrpc) on the host and inside an MXC process container;
# writes policies and outputs to .\out\.
# Usage (Windows PowerShell 5.1, not elevated), from a folder whose path has no spaces, e.g. C:\mxc-pipe-repro:
#   powershell -ExecutionPolicy Bypass -File run.ps1 -WxcExec <path>\wxc-exec.exe -VsRoot <VS install dir>
# Stops every running mspdbsrv.exe on the machine (don't run it during a build).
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
$env:VCVARS = Join-Path $VsRoot 'VC\Auxiliary\Build\vcvars64.bat'  # for the host runs of cl-fs.cmd
$polMsvc = New-Policy 'msvc' -extraFs @{ readonlyPaths = @($VsRoot, "${env:ProgramFiles(x86)}\Windows Kits") } -envVars @("VCVARS=$env:VCVARS") `
  -pc @{ filesystem = @{ enumeratePaths = @('C:\') } }  # cmd and vcvars need to list ancestors
$msvcPc = { param($mode) @{ filesystem = @{ enumeratePaths = @('C:\') }; captureDenials = @{ mode = $mode; outputPath = "$out\denials-msvc-$mode.json" } } }
$polMsvcBlock = New-Policy 'msvc-block' -extraFs @{ readonlyPaths = @($VsRoot, "${env:ProgramFiles(x86)}\Windows Kits") } -envVars @("VCVARS=$env:VCVARS") -pc (& $msvcPc 'block')
$polMsvcAllow = New-Policy 'msvc-allow' -extraFs @{ readonlyPaths = @($VsRoot, "${env:ProgramFiles(x86)}\Windows Kits") } -envVars @("VCVARS=$env:VCVARS") -pc (& $msvcPc 'allow')

# --- runner ---------------------------------------------------------------------------------------------
function Invoke-Case([string]$label, [string]$policy, [string[]]$cmd, [switch]$ContainerOnly) {
  $file = Join-Path $out "$label.txt"
  $lines = @("### $label")
  if (-not $ContainerOnly) {
    $lines += '### host'
    $lines += (& $cmd[0] $cmd[1..($cmd.Count - 1)] 2>&1 | ForEach-Object { "$_" })
  }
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

# 2. cl /Zi /FS and mspdbsrv's endpoint.
$mspdbsrv = Get-ChildItem "$VsRoot\VC\Tools\MSVC\*\bin\Hostx64\x64\mspdbsrv.exe" | Select-Object -Last 1 -ExpandProperty FullName
Invoke-Case 'cl-fs' $polMsvc @("$env:SystemRoot\System32\cmd.exe", '/c', (Join-Path $root 'cl-fs.cmd'))
Invoke-Case 'rpc-mspdbsrv' $polMsvc ((PsFile 'rpc-probe.ps1') + @('-Mode', 'mspdbsrv', '-Mspdbsrv', $mspdbsrv)) -ContainerOnly

# 3. Does cl reach an mspdbsrv running next to it? Server call counter before/after cl.
Get-Process mspdbsrv -ErrorAction SilentlyContinue | Stop-Process -Force  # host server from step 2's host run
Invoke-Case 'cl-fs-log' $polMsvc @("$env:SystemRoot\System32\cmd.exe", '/c', (Join-Path $root 'cl-fs-log.cmd'))

# 4. captureDenials allow without, then with, a host mspdbsrv running: does the container's cl use the host's?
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
