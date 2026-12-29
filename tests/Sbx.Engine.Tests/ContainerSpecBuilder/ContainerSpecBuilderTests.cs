using Sbx.Engine;

namespace Sbx.Engine.Tests.ContainerSpecs;

public class ContainerSpecBuilderTests
{
    const string Project = @"C:\Users\u\code\app";
    static readonly InstallLayout Install = new(@"C:\tools\sbx");
    static readonly ProfilePaths Profile = ProfilePaths.For(@"C:\Users\u\AppData\Local\sbx\p\abc123");
    static readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase) { @"C:\Users\u\tool.json", @"C:\Users\u\notes.txt" };

    readonly FakeFolderView view = new(Project, @"C:\Users\u\code\other", @"C:\Users\u\.ssh", @"C:\Users\u\Documents",
        @"C:\Users\u\AppData\Local\sbx\p\def456", @"C:\Users\u\AppData\Roaming", @"C:\tools\sbx\git", @"C:\tools\other");

    static SandboxConfig Config(NetworkPreset network = NetworkPreset.None, params Mount[] mounts) =>
        new(Project, Path.Combine(Project, @".sbx\config.json"), mounts, ShellKind.Cmd, network, new Dictionary<string, EnvValue>());

    ContainerSpec Build(SandboxConfig config, ushort? port = null) =>
        ContainerSpecBuilder.Build(config, Profile, Install, @"C:\Windows\System32\cmd.exe", port, view, f => Files.Contains(f), d => sandboxFolderExists);

    bool sandboxFolderExists = true;

    [Fact]
    public void MissingSandboxFolderIsNotGranted()
    {
        sandboxFolderExists = false;
        var spec = Build(Config(NetworkPreset.None, new Mount(Project, MountMode.ReadWrite, null)));
        Assert.DoesNotContain(Path.Combine(Project, ".sbx"), spec.ReadOnly);
    }

    [Fact]
    public void GrantsFollowMountsProfileSandboxFolderDefaultTreesAndInstallFolder()
    {
        var spec = Build(Config(NetworkPreset.None,
            new Mount(Project, MountMode.ReadWrite, null),
            new Mount(@"C:\Users\u\code\other", MountMode.ReadOnly, null),
            new Mount(@"C:\Users\u\.ssh", MountMode.ReadOnly, AliasPath.InProfile(".ssh")),
            new Mount(@"C:\Users\u\tool.json", MountMode.ReadWrite, AliasPath.InProfile("tool.json")),
            new Mount(@"C:\Users\u\notes.txt", MountMode.ReadOnly, null)));

        Assert.Equal([Project, Profile.Root], spec.ReadWrite);
        Assert.Equal(
            [
                @"C:\Users\u\code\other", @"C:\Users\u\.ssh", @"C:\Users\u\notes.txt",
                Path.Combine(Project, ".sbx"),
                @"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)",
                Install.Folder,
            ],
            spec.ReadOnly, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"C:\Users\u\tool.json", spec.ReadOnly.Concat(spec.ReadWrite));
    }

    [Fact]
    public void ListingEnumeratesTheRootAndDeniesSiblingsOfGrants()
    {
        var spec = Build(Config(NetworkPreset.None, new Mount(Project, MountMode.ReadWrite, null)));

        Assert.Equal([@"C:\"], spec.Enumerate);
        Assert.Contains(@"C:\Users\u\code\other", spec.Denied);
        Assert.Contains(@"C:\Users\u\Documents", spec.Denied);
        Assert.Contains(@"C:\Users\u\AppData\Local\sbx\p\def456", spec.Denied);
        Assert.Contains(@"C:\tools\other", spec.Denied);
        Assert.DoesNotContain(@"C:\tools\sbx", spec.Denied);
    }

    [Theory]
    [InlineData(NetworkPreset.None)]
    [InlineData(NetworkPreset.ClaudeApiOnly)]
    [InlineData(NetworkPreset.All)]
    public void NetworkWorkingDirectoryAndCommandLine(NetworkPreset preset)
    {
        var spec = Build(Config(preset), preset == NetworkPreset.ClaudeApiOnly ? (ushort)50123 : null);

        NetworkSpec expected = preset switch
        {
            NetworkPreset.None => new NetworkSpec.None(),
            NetworkPreset.ClaudeApiOnly => new NetworkSpec.ViaProxy(50123),
            _ => new NetworkSpec.All(),
        };
        Assert.Equal(expected, spec.Network);
        Assert.Equal(Project, spec.WorkingDirectory);
        Assert.Equal(@"""C:\tools\sbx\sbx.exe"" _container-init -- ""C:\Windows\System32\cmd.exe""", spec.CommandLine);
        Assert.Empty(spec.Environment);
    }

    [Fact]
    public void ClaudeVoiceGivesCmdTheLauncherMacro()
    {
        var spec = Build(Config() with { Workarounds = [Workaround.ClaudeVoice] });

        Assert.EndsWith(@"""C:\Windows\System32\cmd.exe"" /K doskey claude=""%SBX_CLAUDE_LAUNCHER%"" claude $*", spec.CommandLine);
    }

    [Fact]
    public void ProxiedPresetWithoutAPortIsRefused() =>
        Assert.Throws<ArgumentException>(() => Build(Config(NetworkPreset.ClaudeApiOnly)));

    [Fact]
    public void IsReadableUnderAGrantButNotUnderADenyOrOutsideEveryGrant()
    {
        var spec = Build(Config(NetworkPreset.None, new Mount(Project, MountMode.ReadWrite, null)));

        Assert.True(spec.IsReadable(@"C:\Windows\System32"));
        Assert.True(spec.IsReadable(Path.Combine(Project, "src")));
        Assert.True(spec.IsReadable(@"C:\tools\sbx\git\usr\bin"));
        Assert.False(spec.IsReadable(@"C:\Users\u\code\other\bin"));
        Assert.False(spec.IsReadable(@"C:\Users\u\AppData\Local\Microsoft\WindowsApps"));
        Assert.False(spec.IsReadable(@"D:\bin"));
    }
}
