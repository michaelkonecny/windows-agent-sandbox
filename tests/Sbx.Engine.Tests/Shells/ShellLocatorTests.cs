using Sbx.Engine;

namespace Sbx.Engine.Tests.Shells;

public class ShellLocatorTests
{
    static readonly InstallLayout Install = new(@"C:\tools\sbx");
    readonly FakeShellHost host = new();
    ShellLocator Locator => new(Install, host);

    [Fact]
    public void PwshFoundInProgramFilesPicksTheHighestVersion()
    {
        host.Files.Add(@"C:\Program Files\PowerShell\7\pwsh.exe");
        host.Files.Add(@"C:\Program Files\PowerShell\7.6\pwsh.exe");
        Assert.Equal(@"C:\Program Files\PowerShell\7.6\pwsh.exe", Locator.Find(ShellKind.Pwsh));
    }

    [Fact]
    public void PwshFromTheStoreResolvesItsAppExecutionAlias()
    {
        const string target = @"C:\Program Files\WindowsApps\Microsoft.PowerShell_7.7.0.0_x64__8wekyb3d8bbwe\pwsh.exe";
        host.AppExecLinks[@"C:\Users\u\AppData\Local\Microsoft\WindowsApps\pwsh.exe"] = target;
        host.Files.Add(target);
        Assert.Equal(target, Locator.Find(ShellKind.Pwsh));
    }

    [Fact]
    public void PwshOnPathIsFound()
    {
        host.Variables["PATH"] = @"C:\Windows\System32;C:\Users\u\pwsh";
        host.Files.Add(@"C:\Users\u\pwsh\pwsh.exe");
        Assert.Equal(@"C:\Users\u\pwsh\pwsh.exe", Locator.Find(ShellKind.Pwsh));
    }

    [Fact]
    public void PwshNotInstalledIsNotFound()
    {
        Assert.Null(Locator.Find(ShellKind.Pwsh));
        Assert.False(Locator.All().Single(s => s.Kind == ShellKind.Pwsh).Found);
    }

    [Fact]
    public void GitBashIsTheBundlesBashAndMissingWithoutTheBundle()
    {
        Assert.Null(Locator.Find(ShellKind.GitBash));
        host.Files.Add(Install.BashExe);
        Assert.Equal(Install.BashExe, Locator.Find(ShellKind.GitBash));
    }

    [Fact]
    public void CmdAndPowerShellComeFromSystem32()
    {
        host.Files.Add(@"C:\Windows\System32\cmd.exe");
        host.Files.Add(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe");
        Assert.Equal(@"C:\Windows\System32\cmd.exe", Locator.Find(ShellKind.Cmd));
        Assert.Equal(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", Locator.Find(ShellKind.PowerShell));
    }
}
