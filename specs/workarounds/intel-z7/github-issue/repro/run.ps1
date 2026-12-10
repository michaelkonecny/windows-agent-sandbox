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
