using System.Diagnostics;
using System.Text;
using Sbx.Engine;

namespace Sbx.Engine.Tests.Shells;

/// <summary>E78: the <c>claude</c> function the powershell / pwsh startup script defines (spec, Claude Code status line).</summary>
[Trait("Category", "integration")]
public sealed class PowerShellClaudeFunctionTests : IDisposable
{
    const string WindowsPowerShell = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
    const string Pwsh = @"C:\Program Files\PowerShell\7\pwsh.exe";

    readonly string fake = Directory.CreateTempSubdirectory("sbx-psclaude-").FullName;

    public PowerShellClaudeFunctionTests()
    {
        File.WriteAllText(Path.Combine(fake, "claude.bat"), "@echo ARGS[%*]\r\n");
        File.WriteAllText(Path.Combine(fake, "launcher.bat"), "@echo LAUNCHER[%*]\r\n");
    }

    public void Dispose() => TempTree.Delete(fake);

    string[] Run(ShellKind kind, string exe, string? settings, bool launcher = false)
    {
        if (!File.Exists(exe)) Assert.Skip($"{exe} not installed");
        string line = ShellCatalog.CommandLine(kind, exe, new InstallLayout(@"C:\tools\sbx"), claudeSettings: true);
        string script = Encoding.Unicode.GetString(Convert.FromBase64String(line[(line.LastIndexOf(' ') + 1)..]));
        var start = new ProcessStartInfo(exe) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand",
                     Convert.ToBase64String(Encoding.Unicode.GetBytes(script + "; claude -c 'a b'")) })
            start.ArgumentList.Add(arg);
        start.Environment["PATH"] = $"{fake};{Environment.GetEnvironmentVariable("PATH")}";
        start.Environment.Remove("SBX_CLAUDE_SETTINGS");
        if (settings is not null) start.Environment["SBX_CLAUDE_SETTINGS"] = settings;
        start.Environment.Remove("SBX_CLAUDE_LAUNCHER");
        if (launcher) start.Environment["SBX_CLAUDE_LAUNCHER"] = Path.Combine(fake, "launcher.bat");
        using var p = Process.Start(start)!;
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return output.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
    }

    [Theory]
    [InlineData(ShellKind.PowerShell, WindowsPowerShell)]
    [InlineData(ShellKind.Pwsh, Pwsh)]
    public void WithTheVariableTheSettingsGoInFrontOfTheUsersArguments(ShellKind kind, string exe) =>
        Assert.Equal(["ARGS[--settings \"C:\\x y\\s.json\" -c \"a b\"]"], Run(kind, exe, @"C:\x y\s.json"));

    [Theory]
    [InlineData(ShellKind.PowerShell, WindowsPowerShell)]
    [InlineData(ShellKind.Pwsh, Pwsh)]
    public void WithoutTheVariableOnlyTheUsersArguments(ShellKind kind, string exe) =>
        Assert.Equal(["ARGS[-c \"a b\"]"], Run(kind, exe, null));

    [Theory]
    [InlineData(ShellKind.PowerShell, WindowsPowerShell)]
    [InlineData(ShellKind.Pwsh, Pwsh)]
    public void WithTheLauncherVariableTheLauncherGetsClaudesPathFirst(ShellKind kind, string exe) =>
        Assert.Equal([$"LAUNCHER[{Path.Combine(fake, "claude.bat")} --settings \"C:\\x y\\s.json\" -c \"a b\"]"],
            Run(kind, exe, @"C:\x y\s.json", launcher: true));
}
