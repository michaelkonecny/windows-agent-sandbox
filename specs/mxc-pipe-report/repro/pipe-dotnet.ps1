# NamedPipeClientStream.Connect to a pipe this process just created.
# Under Windows PowerShell 5.1 (.NET Framework, the runtime of MSBuild.exe and devenv) Connect calls WaitNamedPipe
# first and retries while it returns ERROR_FILE_NOT_FOUND, so in a process container it times out for a plain
# name. Under PowerShell 7 (.NET) Connect calls CreateFile first and only waits on ERROR_PIPE_BUSY.
foreach ($name in "mxcrepro-net-$PID", "LOCAL\mxcrepro-net-$PID") {
  $srv = New-Object System.IO.Pipes.NamedPipeServerStream($name, 'InOut', 1, 'Byte', 'Asynchronous')
  $null = $srv.BeginWaitForConnection($null, $null)
  $cli = New-Object System.IO.Pipes.NamedPipeClientStream('.', $name, 'InOut')
  $sw = [Diagnostics.Stopwatch]::StartNew()
  try { $cli.Connect(3000); "$name  Connect(3000)  OK after $($sw.ElapsedMilliseconds) ms" }
  catch { "$name  Connect(3000)  FAIL after $($sw.ElapsedMilliseconds) ms: $($_.Exception.InnerException.GetType().Name)" }
  finally { $cli.Dispose(); $srv.Dispose() }
}
