using System.Diagnostics;
using Sbx.Engine;

namespace Sbx.Engine.Tests.Interop;

[Trait("Category", "integration")]
public sealed class InteropTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("sbx-interop-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void JunctionCreateInspectRemoveLeavesTheTargetIntact()
    {
        string target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
        File.WriteAllText(Path.Combine(target, "keep.txt"), "keep");
        string link = Path.Combine(root, "link");

        ReparsePoints.CreateJunction(link, target);

        Assert.Equal(target, ReparsePoints.JunctionTarget(link));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(link, "keep.txt")));
        Assert.Null(ReparsePoints.JunctionTarget(target));

        ReparsePoints.RemoveJunction(link);

        Assert.False(Directory.Exists(link));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(target, "keep.txt")));
        Assert.Throws<IOException>(() => ReparsePoints.RemoveJunction(target));
    }

    [Fact]
    public void HardlinkSharesTheFileIdentity()
    {
        string source = Path.Combine(root, "source.txt");
        File.WriteAllText(source, "a");
        string link = Path.Combine(root, "link.txt");
        string other = Path.Combine(root, "other.txt");
        File.WriteAllText(other, "a");

        FileLinks.CreateHardLink(link, source);

        Assert.Equal(FileLinks.Identity(source), FileLinks.Identity(link));
        Assert.NotEqual(FileLinks.Identity(source), FileLinks.Identity(other));
        Assert.Equal(2u, FileLinks.LinkCount(source));
    }

    [Fact]
    public void NamedEventSetInOneHandleIsSeenThroughTheName()
    {
        string name = $@"Local\sbx-test-{Guid.NewGuid():N}";
        Assert.False(NamedEvent.TrySet(name));
        using var e = NamedEvent.Create(name);
        Assert.False(e.WaitOne(0));
        Assert.True(NamedEvent.TrySet(name));
        Assert.True(e.WaitOne(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void ProcessStartTimeMatchesAndGoneProcessesHaveNone()
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul") { CreateNoWindow = true })!;
        var start = ProcessProbe.StartTime((uint)p.Id);
        Assert.NotNull(start);
        Assert.InRange(start.Value, p.StartTime.ToUniversalTime().AddSeconds(-1), p.StartTime.ToUniversalTime().AddSeconds(1));

        ProcessProbe.Terminate((uint)p.Id);
        Assert.True(ProcessProbe.WaitForExit((uint)p.Id, TimeSpan.FromSeconds(5)));
        p.WaitForExit();
        Assert.Null(ProcessProbe.StartTime((uint)p.Id));
        ProcessProbe.Terminate((uint)p.Id);   // already gone: no-op
    }

    [Fact]
    public void LogonEnvironmentHasTheUserProfileButNotThisProcessesOwnVariables()
    {
        Environment.SetEnvironmentVariable("SBX_ONLY_IN_PROCESS", "1");
        var env = LogonEnvironment.ForCurrentUser();
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), env["USERPROFILE"], ignoreCase: true);
        Assert.False(env.ContainsKey("SBX_ONLY_IN_PROCESS"));
    }

    [Fact]
    public void AppExecLinkTargetOfANormalFileIsNull()
    {
        string file = Path.Combine(root, "plain.exe");
        File.WriteAllText(file, "");
        Assert.Null(ReparsePoints.AppExecLinkTarget(file));
        Assert.Null(ReparsePoints.AppExecLinkTarget(Path.Combine(root, "missing.exe")));
    }

    [Fact]
    public void AppExecLinkOfStorePwshPointsIntoWindowsApps()
    {
        string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\pwsh.exe");
        if (!File.Exists(alias)) Assert.Skip("Store pwsh not installed");
        string? target = ReparsePoints.AppExecLinkTarget(alias);
        Assert.NotNull(target);
        Assert.Contains(@"\WindowsApps\", target);
        Assert.EndsWith("pwsh.exe", target);
    }
}
