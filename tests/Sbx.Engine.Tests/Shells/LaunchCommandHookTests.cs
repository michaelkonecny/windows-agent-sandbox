using System.Diagnostics;
using System.Text;
using Sbx.Engine;

namespace Sbx.Engine.Tests.Shells;

/// <summary>E102–E104: each shell runs <c>SBX_COMMAND</c> once and removes it first (spec, Launch command technical design).</summary>
[Trait("Category", "integration")]
public sealed class LaunchCommandHookTests
{
    const string WindowsPowerShell = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
    const string Pwsh = @"C:\Program Files\PowerShell\7\pwsh.exe";
    const string Cmd = @"C:\Windows\System32\cmd.exe";
    static readonly InstallLayout Install = new(@"C:\tools\sbx");

    static string[] Run(ProcessStartInfo start, string? launchCommand, string stdin = "")
    {
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.UseShellExecute = false;
        start.StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        start.Environment.Remove("SBX_COMMAND");
        if (launchCommand is not null) start.Environment["SBX_COMMAND"] = launchCommand;
        using var p = Process.Start(start)!;
        p.StandardInput.Write(stdin);
        p.StandardInput.Close();
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return output.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);   // cmd echoes the space before an `&`
    }

    static string[] RunBashPromptCommand(string? launchCommand)
    {
        if (!File.Exists(RepoBundle.Bash)) Assert.Skip($"no bundle at {RepoBundle.Bash} — run tools/build_bundle.py");
        var start = new ProcessStartInfo(RepoBundle.Bash);
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("""PS1='$ '; eval "$PROMPT_COMMAND"; eval "$PROMPT_COMMAND"; echo "PS1[$PS1]"; bash -c 'echo "child[${SBX_COMMAND-unset}]"'""");
        start.Environment["PATH"] = Path.GetDirectoryName(RepoBundle.Bash);
        start.Environment["PROMPT_COMMAND"] = ShellCatalog.Variables(ShellKind.GitBash, "app", null)["PROMPT_COMMAND"];
        return Run(start, launchCommand);
    }

    [Fact]
    public void BashPromptCommandRunsTheCommandOnceAfterUnsettingIt() =>
        Assert.Equal(["ran [unset]", "PS1[(sbx:${SBX_SANDBOX}) $ ]", "child[unset]"],
            RunBashPromptCommand("""echo "ran [${SBX_COMMAND-unset}]" """));

    [Fact]
    public void BashPromptCommandWithoutTheVariableRunsNothing() =>
        Assert.Equal(["PS1[(sbx:${SBX_SANDBOX}) $ ]", "child[unset]"], RunBashPromptCommand(null));

    static string[] RunPowerShellStartup(ShellKind kind, string exe, string? launchCommand)
    {
        if (!File.Exists(exe)) Assert.Skip($"{exe} not installed");
        string line = ShellCatalog.CommandLine(kind, exe, Install, claudeSettings: true, launchCommand: launchCommand);
        var start = new ProcessStartInfo(exe);
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", line[(line.LastIndexOf(' ') + 1)..] })
            start.ArgumentList.Add(arg);
        return Run(start, launchCommand);
    }

    [Theory]
    [InlineData(ShellKind.PowerShell, WindowsPowerShell)]
    [InlineData(ShellKind.Pwsh, Pwsh)]
    public void PowerShellStartupRunsTheCommandAfterDefiningClaudeAndRemovingTheVariable(ShellKind kind, string exe) =>
        Assert.Equal(["ran [] Function"],
            RunPowerShellStartup(kind, exe, "\"ran [$env:SBX_COMMAND] $((Get-Command claude).CommandType)\""));

    [Theory]
    [InlineData(ShellKind.PowerShell, WindowsPowerShell)]
    [InlineData(ShellKind.Pwsh, Pwsh)]
    public void PowerShellStartupWithoutTheVariableRunsNothing(ShellKind kind, string exe) =>
        Assert.Empty(RunPowerShellStartup(kind, exe, null));

    [Fact]
    public void CmdRunsTheCommandAsTypedThenHasNoVariable()
    {
        string line = ShellCatalog.CommandLine(ShellKind.Cmd, Cmd, Install, claudeSettings: false, launchCommand: "echo one & echo [%SBXT_VALUE%]");
        var start = new ProcessStartInfo(Cmd) { Arguments = line[(Cmd.Length + 3)..] };   // after the quoted executable and its space
        start.Environment["SBXT_VALUE"] = "two";
        string[] output = Run(start, "set by sbx", "if defined SBX_COMMAND (echo still defined) else (echo not defined)\r\nexit\r\n");

        Assert.Contains("one", output);
        Assert.Contains("[two]", output);   // a %VAR% in the command expands, as typed
        Assert.Contains("not defined", output);
        Assert.True(Array.IndexOf(output, "[two]") < Array.IndexOf(output, "not defined"));
    }
}
