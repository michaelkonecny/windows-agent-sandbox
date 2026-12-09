# .NET Framework (Windows PowerShell 5.1): NamedPipeClientStream.Connect to a pipe this process just created.
# Connect calls WaitNamedPipe first and retries while it returns ERROR_FILE_NOT_FOUND, so in a process
# container it times out for a plain name. This is the client MSBuild.exe uses for its worker-node pipes.
foreach ($name in "mxcrepro-net-$PID", "LOCAL\mxcrepro-net-$PID") {
  $srv = New-Object System.IO.Pipes.NamedPipeServerStream($name, 'InOut', 1, 'Byte', 'Asynchronous')
  $null = $srv.BeginWaitForConnection($null, $null)
  $cli = New-Object System.IO.Pipes.NamedPipeClientStream('.', $name, 'InOut')
  $sw = [Diagnostics.Stopwatch]::StartNew()
  try { $cli.Connect(3000); "$name  Connect(3000)  OK after $($sw.ElapsedMilliseconds) ms" }
  catch { "$name  Connect(3000)  FAIL after $($sw.ElapsedMilliseconds) ms: $($_.Exception.InnerException.GetType().Name)" }
  finally { $cli.Dispose(); $srv.Dispose() }
}
