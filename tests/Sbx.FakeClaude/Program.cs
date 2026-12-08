// Stand-in claude: prints each argument as ARG[<arg>]; given --settings <file>, runs the file's statusLine.command through
// CLAUDE_CODE_GIT_BASH_PATH -c, {} on stdin, as Claude Code does, and prints STATUSLINE[<its output>].
using System.Diagnostics;
using System.Text.Json.Nodes;

foreach (string a in args) Console.WriteLine($"ARG[{a}]");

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
