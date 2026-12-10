# NamedPipeClientStream.Connect to a pipe this process just created, for a plain and a LOCAL\ name, each with
# the default DACL and with MSBuild's node-pipe DACL (one allow entry: the token owner, ReadWrite; owner set to it).
# Under Windows PowerShell 5.1 (.NET Framework, the runtime of MSBuild.exe and devenv) Connect calls WaitNamedPipe
# first and retries while it returns ERROR_FILE_NOT_FOUND, so in a process container it times out for a plain
# name. Under PowerShell 7 (.NET) Connect calls CreateFile first and only waits on ERROR_PIPE_BUSY.
$owner = [Security.Principal.WindowsIdentity]::GetCurrent().Owner
function New-MSBuildSecurity {
  $s = New-Object System.IO.Pipes.PipeSecurity
  $s.AddAccessRule((New-Object System.IO.Pipes.PipeAccessRule($owner, 'ReadWrite', 'Allow')))
  $s.SetOwner($owner)
  $s
}
function New-Server([string]$name, $security) {
  if (-not $security) { return New-Object System.IO.Pipes.NamedPipeServerStream($name, 'InOut', 1, 'Byte', 'Asynchronous') }
  if ($PSVersionTable.PSEdition -eq 'Desktop') {
    return New-Object System.IO.Pipes.NamedPipeServerStream($name, 'InOut', 1, 'Byte', 'Asynchronous', 4096, 4096, $security)
  }
  [System.IO.Pipes.NamedPipeServerStreamAcl]::Create($name, 'InOut', 1, 'Byte', 'Asynchronous', 4096, 4096, $security)
}
function Get-Inner($e) { while ($e.InnerException) { $e = $e.InnerException }; $e.GetType().Name }

foreach ($dacl in 'default', 'msbuild') {
  foreach ($name in "mxcrepro-net-$dacl-$PID", "LOCAL\mxcrepro-net-$dacl-$PID") {
    $label = "{0,-34} DACL {1,-8}" -f $name, $dacl
    $sec = if ($dacl -eq 'msbuild') { New-MSBuildSecurity } else { $null }
    try { $srv = New-Server $name $sec } catch { "$label  create  FAIL: $(Get-Inner $_.Exception)"; continue }
    $null = $srv.BeginWaitForConnection($null, $null)
    $cli = New-Object System.IO.Pipes.NamedPipeClientStream('.', $name, 'InOut')
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try { $cli.Connect(3000); "$label  Connect(3000)  OK after $($sw.ElapsedMilliseconds) ms" }
    catch { "$label  Connect(3000)  FAIL after $($sw.ElapsedMilliseconds) ms: $(Get-Inner $_.Exception)" }
    finally { $cli.Dispose(); $srv.Dispose() }
  }
}
