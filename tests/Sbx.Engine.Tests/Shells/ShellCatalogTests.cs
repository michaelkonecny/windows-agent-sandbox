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
            ShellCatalog.CommandLine(ShellKind.GitBash, Install.BashExe, Install));
        Assert.Equal(AttachMode.VtRelay, ShellCatalog.Attach(ShellKind.GitBash));
        Assert.Equal("1", ShellCatalog.Variables(ShellKind.GitBash)["CHERE_INVOKING"]);
    }

    [Theory]
    [InlineData(ShellKind.Cmd, @"C:\Windows\System32\cmd.exe")]
    [InlineData(ShellKind.PowerShell, @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe")]
    [InlineData(ShellKind.Pwsh, @"C:\Program Files\PowerShell\7\pwsh.exe")]
    public void OtherShellsRunTheirExecutableOnTheInheritedConsole(ShellKind kind, string exe)
    {
        Assert.Equal($"\"{exe}\"", ShellCatalog.CommandLine(kind, exe, Install));
        Assert.Equal(AttachMode.Inherit, ShellCatalog.Attach(kind));
        Assert.Empty(ShellCatalog.Variables(kind));
        Assert.Equal([Path.GetDirectoryName(exe)!], ShellCatalog.Folders(kind, exe, Install));
    }
}
