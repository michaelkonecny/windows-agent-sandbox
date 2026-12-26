using System.Text;
using Sbx.Engine;

namespace Sbx.Engine.Tests.Shells;

public class ShellCatalogTests
{
    static readonly InstallLayout Install = new(@"C:\tools\sbx");

    [Theory]
    [InlineData(ShellKind.GitBash, "git-bash", "Git Bash")]
    [InlineData(ShellKind.Cmd, "cmd", "Command Prompt")]
    [InlineData(ShellKind.PowerShell, "powershell", "PowerShell 5.1")]
    [InlineData(ShellKind.Pwsh, "pwsh", "PowerShell 7+")]
    public void KindsConfigValuesAndFullNamesMatchTheSpec(ShellKind kind, string value, string fullName)
    {
        Assert.Equal(value, ShellCatalog.ConfigValue(kind));
        Assert.Equal(fullName, ShellCatalog.FullName(kind));
        Assert.True(ShellCatalog.TryParse(value, out var parsed));
        Assert.Equal(kind, parsed);
    }

    [Fact]
    public void EveryKindIsListedAndUnknownValuesDontParse()
    {
        Assert.Equal(4, ShellCatalog.All.Count);
        Assert.False(ShellCatalog.TryParse("bash", out _));
        Assert.False(ShellCatalog.TryParse("CMD", out _));
    }

    [Fact]
    public void GitBashRunsBundleBashAsLoginShellUnderPtybridgeOverVtRelay()
    {
        Assert.Equal(
            @"""C:\tools\sbx\git\usr\bin\ptybridge.exe"" ""C:\tools\sbx\git\usr\bin\bash.exe"" --login",
            ShellCatalog.CommandLine(ShellKind.GitBash, Install.BashExe, Install, claudeSettings: true));   // the claude shim is on PATH instead
        Assert.Equal(AttachMode.VtRelay, ShellCatalog.Attach(ShellKind.GitBash));
        Assert.Equal("1", ShellCatalog.Variables(ShellKind.GitBash, "app", null)["CHERE_INVOKING"]);
    }

    [Fact]
    public void CmdRunsItsExecutableOnTheInheritedConsole()
    {
        const string exe = @"C:\Windows\System32\cmd.exe";
        Assert.Equal($"\"{exe}\"", ShellCatalog.CommandLine(ShellKind.Cmd, exe, Install, claudeSettings: false));
        Assert.Equal($"\"{exe}\" /K doskey claude=claude --settings \"%SBX_CLAUDE_SETTINGS%\" $*",
            ShellCatalog.CommandLine(ShellKind.Cmd, exe, Install, claudeSettings: true));
        Assert.Equal(AttachMode.Inherit, ShellCatalog.Attach(ShellKind.Cmd));
        Assert.Equal([Path.GetDirectoryName(exe)!], ShellCatalog.Folders(ShellKind.Cmd, exe, Install));
        Assert.Empty(ShellCatalog.LeadingFolders(ShellKind.Cmd, Install));
    }

    [Fact]
    public void CmdStartsClaudeThroughTheLauncherWithClaudeVoice()
    {
        const string exe = @"C:\Windows\System32\cmd.exe";
        Assert.Equal($"\"{exe}\" /K doskey claude=\"%SBX_CLAUDE_LAUNCHER%\" claude --settings \"%SBX_CLAUDE_SETTINGS%\" $*",
            ShellCatalog.CommandLine(ShellKind.Cmd, exe, Install, claudeSettings: true, claudeLauncher: true));
        Assert.Equal($"\"{exe}\" /K doskey claude=\"%SBX_CLAUDE_LAUNCHER%\" claude $*",
            ShellCatalog.CommandLine(ShellKind.Cmd, exe, Install, claudeSettings: false, claudeLauncher: true));
        Assert.Equal($"\"{exe}\" /K doskey claude=\"%SBX_CLAUDE_LAUNCHER%\" claude $* & set \"SBX_COMMAND=\" & claude --resume",
            ShellCatalog.CommandLine(ShellKind.Cmd, exe, Install, claudeSettings: false, launchCommand: "claude --resume", claudeLauncher: true));
    }

    [Theory]
    [InlineData(ShellKind.GitBash)]
    [InlineData(ShellKind.PowerShell)]
    [InlineData(ShellKind.Pwsh)]
    public void OtherShellsCommandLinesDontChangeWithClaudeVoice(ShellKind kind)
    {
        const string exe = @"C:\x\shell.exe";
        Assert.Equal(ShellCatalog.CommandLine(kind, exe, Install, claudeSettings: true),
            ShellCatalog.CommandLine(kind, exe, Install, claudeSettings: true, claudeLauncher: true));   // their wrappers read the variable
    }

    [Fact]
    public void CmdRunsTheLaunchCommandVerbatimAfterRemovingItsVariable()
    {
        const string exe = @"C:\Windows\System32\cmd.exe";
        Assert.Equal($"\"{exe}\" /K set \"SBX_COMMAND=\" & claude --resume",
            ShellCatalog.CommandLine(ShellKind.Cmd, exe, Install, claudeSettings: false, launchCommand: "claude --resume"));
        Assert.Equal($"\"{exe}\" /K doskey claude=claude --settings \"%SBX_CLAUDE_SETTINGS%\" $* & set \"SBX_COMMAND=\" & claude --resume",
            ShellCatalog.CommandLine(ShellKind.Cmd, exe, Install, claudeSettings: true, launchCommand: "claude --resume"));
    }

    [Theory]
    [InlineData(ShellKind.GitBash, @"C:\tools\sbx\git\usr\bin\bash.exe")]
    [InlineData(ShellKind.PowerShell, @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe")]
    [InlineData(ShellKind.Pwsh, @"C:\Program Files\PowerShell\7\pwsh.exe")]
    public void OtherShellsCommandLinesDontChangeWithALaunchCommand(ShellKind kind, string exe) =>   // their startup hooks read SBX_COMMAND themselves
        Assert.Equal(ShellCatalog.CommandLine(kind, exe, Install, claudeSettings: true),
            ShellCatalog.CommandLine(kind, exe, Install, claudeSettings: true, launchCommand: "claude"));

    [Fact]
    public void GitBashPutsTheShimsAheadOfAll() =>
        Assert.Equal([@"C:\tools\sbx\shims"], ShellCatalog.LeadingFolders(ShellKind.GitBash, Install));

    [Theory]
    [InlineData(ShellKind.PowerShell, @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe")]
    [InlineData(ShellKind.Pwsh, @"C:\Program Files\PowerShell\7\pwsh.exe")]
    public void PowerShellsRunTheirExecutableWithThePromptWrapperOnTheInheritedConsole(ShellKind kind, string exe)
    {
        string line = ShellCatalog.CommandLine(kind, exe, Install, claudeSettings: true);
        Assert.Equal(line, ShellCatalog.CommandLine(kind, exe, Install, claudeSettings: false));   // the function checks the variable itself
        string prefix = $"\"{exe}\" -NoExit -EncodedCommand ";
        Assert.StartsWith(prefix, line);
        string script = Encoding.Unicode.GetString(Convert.FromBase64String(line[prefix.Length..]));
        Assert.Contains("$function:prompt", script);                         // wraps the prompt the profiles left
        Assert.Contains("function global:prompt", script);
        Assert.Contains("\"(sbx:$env:SBX_SANDBOX) \"", script);              // the name read at prompt time, never pasted into code
        Assert.Contains("function global:claude", script);
        Assert.Contains("'--settings', $env:SBX_CLAUDE_SETTINGS", script);   // behaviour: E78
        Assert.Contains("$env:SBX_CLAUDE_LAUNCHER", script);
        Assert.Equal(AttachMode.Inherit, ShellCatalog.Attach(kind));
        Assert.Empty(ShellCatalog.Variables(kind, "app", null));
        Assert.Equal([Path.GetDirectoryName(exe)!], ShellCatalog.Folders(kind, exe, Install));
    }

    [Theory]
    [InlineData("app", null, "(sbx:app) $P$G")]
    [InlineData("app", "$N$G", "(sbx:app) $N$G")]
    [InlineData("a$b (ci.json)", null, "(sbx:a$$b (ci.json)) $P$G")]
    public void CmdPromptIsTheTagPlusTheLogonPrompt(string name, string? logonPrompt, string expected) =>
        Assert.Equal(expected, ShellCatalog.Variables(ShellKind.Cmd, name, logonPrompt)["PROMPT"]);

    [Fact]
    public void GitBashPromptCommandTagsPs1FromTheVariableNotTheName()
    {
        string command = ShellCatalog.Variables(ShellKind.GitBash, @"C:\code\$app", null)["PROMPT_COMMAND"];
        Assert.Contains("${SBX_SANDBOX}", command);
        Assert.DoesNotContain("$app", command);
        Assert.Contains("\"(sbx:\"*", command);                               // skips a PS1 already tagged
    }
}
