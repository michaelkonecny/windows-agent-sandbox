# Runs the mxc#1706 cases on the host and inside an MXC process container; writes policies and outputs to .\out\.
# Usage (Windows PowerShell 5.1, not elevated), from a folder whose path has no spaces, e.g. C:\mxc-pipe-repro:
#   powershell -ExecutionPolicy Bypass -File run.ps1 -WxcExec <path>\wxc-exec.exe
# Runs in under a minute. The plain-AppContainer control (no MXC) is appcontainer-plain.ps1, run separately.
param(
  [Parameter(Mandatory)][string]$WxcExec
)
# No ErrorActionPreference=Stop: wxc-exec writes to stderr, which PowerShell 5.1 would turn into a terminating error.
$root = $PSScriptRoot
if ($root -match '\s') { throw "Move this folder to a path without spaces (wxc-exec command lines are not quoted here)." }
$out = Join-Path $root 'out'
New-Item -ItemType Directory -Force $out | Out-Null
$ps = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"

# --- policies -------------------------------------------------------------------------------------------
function New-Policy([string]$name, [hashtable]$pc = $null) {
  $p = [ordered]@{
    version     = '1.0.0'
    containment = 'process'
    process     = [ordered]@{ timeout = 120000; inheritDefaultEnv = $true; env = @() }
    filesystem  = [ordered]@{ readwritePaths = @($root) }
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
function PsFile([string]$exe, [string]$script) { @($exe, '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $root $script)) }

"wxc-exec $((Get-Item $WxcExec).VersionInfo.ProductVersion); Windows build $([Environment]::OSVersion.Version.Build).$((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').UBR)"
''

# 1. Headline: WaitNamedPipe vs CreateFile (and a by-name search) on a pipe the same process created.
Invoke-Case 'pipe-win32' $polMin (PsFile $ps 'pipe-win32.ps1')
# 2. The .NET Framework pipe client (MSBuild.exe's) against the same kind of pipe, default and MSBuild's DACL.
Invoke-Case 'pipe-dotnet' $polMin (PsFile $ps 'pipe-dotnet.ps1')
# 3. Same script on modern .NET (PowerShell 7), whose client calls CreateFile first, if installed.
$pwsh = Get-Command pwsh -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if ($pwsh) { Invoke-Case 'pipe-dotnet-core' $polMin (PsFile $pwsh 'pipe-dotnet.ps1') }
else { '### pipe-dotnet-core skipped: pwsh not found'; '' }
# 4. Case 1 with captureDenials mode "allow" (every otherwise-denied access allowed and logged).
Invoke-Case 'pipe-win32-allow' $polAllow (PsFile $ps 'pipe-win32.ps1') -ContainerOnly
