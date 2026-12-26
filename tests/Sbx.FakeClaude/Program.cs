// Stand-in claude: prints each argument as ARG[<arg>]; given --settings <file>, runs the file's statusLine.command through
// CLAUDE_CODE_GIT_BASH_PATH -c, {} on stdin, as Claude Code does, and prints STATUSLINE[<its output>]. Given --stp-probe, calls
// SetThreadPriority with its own thread ID as the handle and prints STP[<result>,<error>] instead.
using System.Diagnostics;
using System.Runtime.InteropServices;
using Sbx.FakeClaude;
using System.Text.Json.Nodes;

foreach (string a in args) Console.WriteLine($"ARG[{a}]");

if (args.Contains("--stp-probe"))   // S91: the thread ID as the handle, as Claude Code's audio module does; dies under strict handle checks
{
    bool ok = NativeMethods.SetThreadPriority((nint)NativeMethods.GetCurrentThreadId(), 15);
    Console.WriteLine($"STP[{(ok ? 1 : 0)},{Marshal.GetLastPInvokeError()}]");
    return 0;
}

int at = Array.IndexOf(args, "--settings");
if (at < 0 || at + 1 >= args.Length) return 0;

string? command = (string?)JsonNode.Parse(File.ReadAllText(args[at + 1]))?["statusLine"]?["command"];
if (command is null)
{
    Console.WriteLine("STATUSLINE-MISSING");
    return 1;
}
var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("CLAUDE_CODE_GIT_BASH_PATH") ?? "bash.exe")
{
    UseShellExecute = false,
    RedirectStandardInput = true,
    RedirectStandardOutput = true,
};
start.ArgumentList.Add("-c");
start.ArgumentList.Add(command);
using var bash = Process.Start(start)!;
bash.StandardInput.Write("{}");
bash.StandardInput.Close();
string output = bash.StandardOutput.ReadToEnd();
bash.WaitForExit();
Console.WriteLine($"STATUSLINE[{output.TrimEnd('\r', '\n')}]");
return bash.ExitCode;
