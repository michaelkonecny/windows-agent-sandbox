#nullable disable warnings
using System.Diagnostics;
using Microsoft.Mxc.Sdk.V1;
using Sbx.Engine;

namespace Sbx.Engine.Tests.ContainerLauncherTests;

public class ContainerLauncherTests
{
    static ContainerSpec Spec(NetworkSpec network, string command = "cmd /c exit 0") => new(
        ReadOnly: [@"C:\Windows", @"C:\Program Files"],
        ReadWrite: [@"C:\work\app"],
        Denied: [@"C:\work\other"],
        Enumerate: [@"C:\"],
        network, @"C:\Windows", command,
        new Dictionary<string, string> { ["A"] = "1", ["PATH"] = @"C:\Windows\System32", ["SystemRoot"] = @"C:\Windows", ["LOCALAPPDATA"] = Path.GetTempPath() });

    /// <summary>A spec whose grants exist: MXC refuses paths that don't.</summary>
    static ContainerSpec RealSpec(string command)
    {
        string work = Directory.CreateTempSubdirectory("sbx-mxc-").FullName;
        return new ContainerSpec([Environment.GetFolderPath(Environment.SpecialFolder.Windows)], [work], [], [Path.GetPathRoot(work)!],
            new NetworkSpec.None(), work, command,
            new Dictionary<string, string>
            {
                ["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                ["LOCALAPPDATA"] = work, ["TEMP"] = work, ["PATH"] = Environment.SystemDirectory,
            });
    }

    [Fact]
    public void RequestCarriesGrantsListingUiEnvironmentAndNoTimeout()
    {
        var r = MxcRequestFactory.Build(Spec(new NetworkSpec.None()));

        Assert.Equal("cmd /c exit 0", r.Command);
        Assert.Equal([@"C:\Windows", @"C:\Program Files"], r.Filesystem.ReadonlyPaths);
        Assert.Equal([@"C:\work\app"], r.Filesystem.ReadwritePaths);
        Assert.Equal([@"C:\work\other"], r.Filesystem.DeniedPaths);
        var pc = Assert.IsType<Containment.ProcessContainer>(r.Containment);
        Assert.Equal([@"C:\"], pc.Filesystem.EnumeratePaths);
        Assert.False(r.Ui.Disable);
        Assert.False(r.InheritDefaultEnvironment);
        Assert.Equal("1", r.Environment["A"]);
        Assert.Null(r.TimeoutMs);
        Assert.Equal(@"C:\Windows", r.WorkingDirectory);
    }

    [Fact]
    public void NetworkNoneDeniesEgress()
    {
        var n = MxcRequestFactory.Build(Spec(new NetworkSpec.None())).Network;
        Assert.Equal(NetworkAction.Deny, n.Egress.Default);
        Assert.Null(n.RuntimeConfig);
        Assert.True(n.Egress.Allow is null or { Count: 0 });
    }

    [Fact]
    public void NetworkViaProxyPinsTheProxyWithTheIngressSettingsItNeeds()
    {
        var n = MxcRequestFactory.Build(Spec(new NetworkSpec.ViaProxy(50123))).Network;
        Assert.Equal(NetworkAction.Deny, n.Egress.Default);
        Assert.Equal("http://127.0.0.1:50123", n.RuntimeConfig.NetworkProxy);
        Assert.Equal(NetworkAction.Allow, n.Ingress.Default);
        Assert.Equal(NetworkAction.Allow, n.Ingress.HostLoopback);
        Assert.True(n.Egress.Allow is null or { Count: 0 });
    }

    [Fact]
    public void NetworkAllAllowsEgress() =>
        Assert.Equal(NetworkAction.Allow, MxcRequestFactory.Build(Spec(new NetworkSpec.All())).Network.Egress.Default);

    [Theory]
    [InlineData(IsolationTier.AppContainerDacl)]
    [InlineData(IsolationTier.AppContainerBfs)]
    [InlineData(IsolationTier.Unknown)]
    [InlineData(null)]
    public void TierOtherThanBaseContainerIsRefused(IsolationTier? tier)
    {
        var launcher = new MxcContainerLauncher(_ => new ProbeOutput { Tier = tier, Probes = null! });
        var e = Assert.Throws<ContainerException>(() => launcher.CheckTier(MxcRequestFactory.Build(Spec(new NetworkSpec.None()))));
        Assert.Contains("BaseContainer", e.Message);
    }

    static readonly Func<(bool, string?, IReadOnlyList<string>)> MxcOk = () => (true, null, ["ProcessContainer"]);

    [Theory]
    [InlineData(26100, 9278)]
    [InlineData(26200, 9278)]
    [InlineData(26300, 9550)]
    [InlineData(28000, 2804)]
    [InlineData(26300, 9974)]
    public void EachReleasesMinimumBuildPasses(int build, int ubr) =>
        ContainerPlatform.Check(MxcOk, () => "Client", () => (build, ubr));

    [Theory]
    [InlineData(26100, 9277)]
    [InlineData(26200, 9277)]
    [InlineData(26300, 9549)]
    [InlineData(28000, 2803)]
    [InlineData(22631, 9999)]
    [InlineData(26657, 1002)]
    public void BuildsBelowTheMinimumOrNotInTheTableFailNamingTheRequirement(int build, int ubr)
    {
        var e = Assert.Throws<NotSupportedHost>(() => ContainerPlatform.Check(MxcOk, () => "Client", () => (build, ubr)));
        Assert.Contains($"{build}.{ubr}", e.Message);
        Assert.Contains("26300.9550", e.Message);
    }

    [Fact]
    public void ServerOrNoProcessContainerFailNamingTheRequirement()
    {
        Assert.Contains("26100.9278", Assert.Throws<NotSupportedHost>(() =>
            ContainerPlatform.Check(MxcOk, () => "Server", () => (26100, 9300))).Message);
        var e = Assert.Throws<NotSupportedHost>(() => ContainerPlatform.Check(() => (false, "no PSEC", []), () => "Client", () => (26100, 9300)));
        Assert.Contains("no PSEC", e.Message);
        Assert.Throws<NotSupportedHost>(() => ContainerPlatform.Check(() => (true, null, ["IsolationSession"]), () => "Client", () => (26100, 9300)));
    }

    [Fact]
    [Trait("Category", "mxc")]
    public async Task SpawnWithPipesReturnsTheExitCodeAndCapturesOutput()
    {
        MxcHost.SkipUnlessSupported();
        using var p = new MxcContainerLauncher().Spawn(RealSpec("cmd.exe /d /c echo from-container& exit 7"), Stdio.Pipes);
        p.Input!.Dispose();
        var output = new StreamReader(p.Output!).ReadToEndAsync(TestContext.Current.CancellationToken);

        Assert.Equal(7, await p.WaitAsync(TestContext.Current.CancellationToken));
        Assert.Contains("from-container", await output);
    }

    [Fact]
    [Trait("Category", "mxc")]
    public async Task KillEndsTheContainersProcesses()
    {
        MxcHost.SkipUnlessSupported();
        using var p = new MxcContainerLauncher().Spawn(RealSpec("cmd.exe /d /c cmd.exe /d /c for /l %i in (1,0,2) do @rem"), Stdio.Pipes);
        var children = await WaitForChildrenAsync(p.Id);
        Assert.NotEmpty(children);

        p.Kill();
        await p.WaitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);

        Assert.Null(ProcessProbe.StartTime(p.Id));
        foreach (uint child in children) Assert.True(ProcessProbe.WaitForExit(child, TimeSpan.FromSeconds(5)), $"child {child} still running");
    }

    static async Task<List<uint>> WaitForChildrenAsync(uint parent)
    {
        for (int i = 0; i < 50; i++)
        {
            using var ps = Process.Start(new ProcessStartInfo("powershell.exe",
                $"-NoProfile -NonInteractive -Command \"(Get-CimInstance Win32_Process -Filter 'ParentProcessId={parent}').ProcessId\"")
                { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            string text = await ps.StandardOutput.ReadToEndAsync();
            var pids = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(uint.Parse).ToList();
            if (pids.Count > 0) return pids;
            await Task.Delay(200);
        }
        return [];
    }
}
