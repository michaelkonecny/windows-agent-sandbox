// Pipe probe (tests.md, Harness): a PipeOptions.CurrentUserOnly server, and a child of this program connecting to it the
// same way. Prints PIPE[ok], PIPE[denied] (the child got UnauthorizedAccessException) or PIPE[err<child exit code>].
using System.Diagnostics;
using System.IO.Pipes;

const int Denied = 5;

if (args is ["client", var pipe])
{
    try
    {
        using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        client.Connect(5000);
        return 0;
    }
    catch (UnauthorizedAccessException) { return Denied; }
    catch (Exception e) { Console.Error.WriteLine($"{e.GetType().Name}: {e.Message}"); return 1; }
}

string name = "sbxprobe-" + Guid.NewGuid().ToString("N")[..8];
using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
var connected = server.WaitForConnectionAsync();
using var child = Process.Start(Environment.ProcessPath!, ["client", name])!;
child.WaitForExit();
string verdict = child.ExitCode switch
{
    0 when connected.Wait(2000) => "ok",
    Denied => "denied",
    var code => "err" + code,
};
Console.WriteLine($"PIPE[{verdict}]");
return 0;
