using System.Text.Json.Nodes;
using Sbx.Engine;
using Sbx.Engine.Tests.EngineTests;

namespace Sbx.Engine.Tests.DistributionTests;

/// <summary>E80–E94: update check, <c>sbx update</c>, Setup's hooks (specs/distribution/tests.md).</summary>
public sealed class DistributionTests : IDisposable
{
    readonly EngineFixture f = new();
    SandboxEngine Engine => f.Engine;
    string CheckFile => Path.Combine(f.Data.Root, "update-check.json");

    public void Dispose() => f.Dispose();

    void Cached(DateTimeOffset checkedAt, string? latest)
    {
        Directory.CreateDirectory(f.Data.Root);
        File.WriteAllText(CheckFile, new JsonObject { ["checkedAt"] = checkedAt.ToString("O"), ["latest"] = latest }.ToJsonString());
    }

    [Fact]
    public void E80_NoCacheMeansACheckIsDueAndItsResultIsWritten()
    {
        f.Releases.Newest = "0.1.5";
        Assert.True(Engine.UpdateCheckDue);
        Engine.CheckForUpdate();
        var o = JsonNode.Parse(File.ReadAllText(CheckFile))!;
        Assert.Equal("0.1.5", (string?)o["latest"]);
        Assert.Equal(f.Now, DateTimeOffset.Parse((string)o["checkedAt"]!));
        Assert.False(Engine.UpdateCheckDue);
    }

    [Fact]
    public void E81_ACheckIsDueOnlyAfter24Hours()
    {
        Cached(f.Now.AddHours(-23), null);
        Assert.False(Engine.UpdateCheckDue);
        Cached(f.Now.AddHours(-25), null);
        Assert.True(Engine.UpdateCheckDue);
    }

    [Theory]
    [InlineData("0.1.4", "sbx 0.1.4 is available (you have 0.1.3) - run 'sbx update'")]
    [InlineData("0.1.3", null)]
    [InlineData("0.1.2", null)]
    [InlineData(null, null)]
    public void E82_TheNoticeNamesANewerCachedVersionOnly(string? latest, string? notice)
    {
        Cached(f.Now, latest);
        Assert.Equal(notice, Engine.UpdateNotice);
    }

    [Fact]
    public void E83_AFailingSourceIsSilentAndStillStampsTheCheckTime()
    {
        Cached(f.Now.AddDays(-2), "0.1.4");
        f.Releases.Throw = new TimeoutException("no network");
        Engine.CheckForUpdate();
        Assert.False(Engine.UpdateCheckDue);
        Assert.Equal("sbx 0.1.4 is available (you have 0.1.3) - run 'sbx update'", Engine.UpdateNotice);   // latest seen kept
    }

    [Fact]
    public void E84_ChecksAreOffWithTheVariableOrWithoutSetup()
    {
        Cached(f.Now.AddDays(-2), "0.1.9");
        f.Variables["SBX_NO_UPDATE_CHECK"] = "1";
        Assert.False(Engine.UpdateCheckDue);
        Assert.Null(Engine.UpdateNotice);
        Engine.CheckForUpdate();
        Assert.Equal(0, f.Releases.Checks);

        f.Variables.Clear();
        f.Releases.IsInstalled = false;
        Assert.False(Engine.UpdateCheckDue);
        Assert.Null(Engine.UpdateNotice);
        Engine.CheckForUpdate();
        Assert.Equal(0, f.Releases.Checks);
    }

    [Fact]
    public void E85_SbxUpdateSourceSelectsTheLocalFolderElseGithub()
    {
        string folder = Directory.CreateDirectory(Path.Combine(f.Root, "releases")).FullName;
        Assert.Equal("SimpleFileSource", SourceOf(VelopackReleaseSource.FromEnvironment(n => n == "SBX_UPDATE_SOURCE" ? folder : null)));
        Assert.Equal("GithubSource", SourceOf(VelopackReleaseSource.FromEnvironment(_ => null)));
        Assert.Equal("https://github.com/michaelkonecny/windows-agent-sandbox", VelopackReleaseSource.Repository);

        static string SourceOf(VelopackReleaseSource s) => s.Source.GetType().Name;
    }

    [Fact]
    public void E86_TheCheckFileLivesInTheDataFolder()
    {
        Engine.CheckForUpdate();
        Assert.True(File.Exists(Path.Combine(f.Data.Root, "update-check.json")));
    }

    [Fact]
    public void E87_NewestAlreadyRunningIsUpToDateWithoutADownload()
    {
        f.Releases.Newest = "0.1.3";
        var r = Engine.Update((_, _) => { }, _ => { });
        Assert.Equal(new UpdateResult("0.1.3", null), r);
        Assert.Empty(f.Releases.Calls);
    }

    [Fact]
    public void E88_ARunningSessionRefusesTheUpdate()
    {
        f.Releases.Newest = "0.1.4";
        f.FakeLiveSession("abc1234567");
        f.FakeLiveSession("def1234567");
        var e = Assert.Throws<SbxException>(() => Engine.Update((_, _) => { }, _ => { }));
        Assert.Equal("2 sessions running - end them first (sbx stop, or exit the shells)", e.Message);
        Assert.Empty(f.Releases.Calls);
    }

    [Fact]
    public void E89_ANewerReleaseIsDownloadedThenHandedToTheUpdater()
    {
        f.Releases.Newest = "0.1.4";
        var progress = new List<int>();
        var started = new List<string>();
        var r = Engine.Update((a, b) => started.Add($"{a}->{b}"), progress.Add);
        Assert.Equal(["0.1.3->0.1.4"], started);
        Assert.Equal(new UpdateResult("0.1.3", "0.1.4"), r);
        Assert.Equal(["download", "apply"], f.Releases.Calls);
        Assert.Equal([50, 100], progress);
    }

    [Fact]
    public void E90_WithoutSetupTheUpdateIsRefused()
    {
        f.Releases.IsInstalled = false;
        var e = Assert.Throws<SbxException>(() => Engine.Update((_, _) => { }, _ => { }));
        Assert.Equal("this sbx wasn't installed by sbx-win-Setup.exe - update it the way you installed it", e.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(@"C:\a;D:\b")]
    public void E91_TheInstallHookAddsTheInstallFolderToTheUserPathOnce(string? before)
    {
        f.UserPath.Value = before;
        Engine.AfterInstall();
        Engine.AfterInstall();
        var entries = f.UserPath.Value!.Split(';');
        Assert.Single(entries, e => e == f.Install.Folder);
        if (before is not null) Assert.Equal(before.Split(';'), entries[..^1]);
        Assert.Equal(1, f.UserPath.Writes);
    }

    [Fact]
    public void E91_AnEntryDifferingInCaseOrTrailingBackslashCountsAsPresent()
    {
        f.UserPath.Value = $@"C:\a;{f.Install.Folder.ToUpperInvariant()}\";
        Engine.AfterInstall();
        Assert.Equal(0, f.UserPath.Writes);
    }

    [Fact]
    public void E92_TheInstallHookRunsTheInstallStepAndSwallowsItsFailure()
    {
        Engine.AfterInstall();
        Assert.True(Engine.IsInstalled);

        f.PlatformSupported = false;
        File.Delete(f.Data.InstalledMarker);
        Engine.AfterInstall();   // no throw
        Assert.False(Engine.IsInstalled);
    }

    [Fact]
    public void E93_TheUninstallHookRemovesSandboxesTheDataFolderAndOnlyItsPathEntry()
    {
        f.ReadyToStart();
        Engine.PrepareStart(f.Ref);
        f.UserPath.Value = $@"C:\a;{f.Install.Folder};D:\b";

        Engine.BeforeUninstall();

        Assert.False(Directory.Exists(f.Data.Root));
        Assert.Equal(@"C:\a;D:\b", f.UserPath.Value);
    }

    [Fact]
    [Trait("Category", "integration")]
    public void E94_TheUninstallHookLeavesHostFilesBehindProfileJunctions()
    {
        string host = Directory.CreateDirectory(Path.Combine(f.Root, "host-ssh")).FullName;
        File.WriteAllText(Path.Combine(host, "id_test"), "key");
        f.ReadyToStart($$"""{ "mounts": [ { "source": ".", "mode": "rw" }, { "source": "{{host.Replace("\\", "/")}}", "target": "@profile/.ssh", "mode": "ro" } ], "shell": "cmd" }""");
        var plan = Engine.PrepareStart(f.Ref);
        Assert.NotNull(ReparsePoints.JunctionTarget(Path.Combine(plan.Sandbox.Profile.Root, ".ssh")));

        Engine.BeforeUninstall();

        Assert.False(Directory.Exists(f.Data.Root));
        Assert.Equal("key", File.ReadAllText(Path.Combine(host, "id_test")));
    }

    [Fact]
    public void E84_AReleaseSourceThatCantTellIfInstalledTurnsChecksOffInsteadOfFailing()
    {
        Cached(f.Now.AddDays(-2), "0.1.9");
        f.Releases.ThrowOnInstalled = new IOException("sq.version unreadable");
        Assert.False(Engine.InstalledBySetup);
        Assert.False(Engine.UpdateCheckDue);
        Assert.Null(Engine.UpdateNotice);
    }

    [Fact]
    public void E89_AnUnreachableSourceIsAOneLineRefusalNamingIt()
    {
        f.Releases.Throw = new TimeoutException("The operation has timed out.");
        var e = Assert.Throws<SbxException>(() => Engine.Update((_, _) => { }, _ => { }));
        Assert.Equal("can't reach the release source: The operation has timed out.", e.Message);
    }

    [Fact]
    public void E89_DeltasAreOffEveryUpdateIsTheFullPackage() =>
        Assert.True(VelopackReleaseSource.Options.MaximumDeltasBeforeFallback < 0);
}
