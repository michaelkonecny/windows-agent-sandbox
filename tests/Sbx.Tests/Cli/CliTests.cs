using Sbx.Engine;

namespace Sbx.Tests.CliTests;

public sealed class CliTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("sbx-cli-").FullName;
    readonly FakeEngine engine = new();
    readonly StringWriter output = new();
    readonly StringWriter error = new();
    readonly List<TimeSpan> delays = [];
    int tuiRuns, updateChecksSpawned;
    bool inputTerminal, outputTerminal;

    public void Dispose() => Directory.Delete(root, recursive: true);

    int Run(params string[] args)
    {
        var env = new CliEnvironment(root, inputTerminal, outputTerminal, @"C:\data\logs\sbx.log", d => delays.Add(d), _ => { tuiRuns++; return 0; },
            () => updateChecksSpawned++);
        return new Cli(engine, output, error, env).Run(args);
    }

    string Out => output.ToString();
    string Err => error.ToString();

    [Theory]
    [InlineData("install", "install")]
    [InlineData("init", "init")]
    [InlineData("stop", "stop")]
    [InlineData("list", "list")]
    [InlineData("rm", "rm")]
    [InlineData("rm --all", "rm-all")]
    public void EachCommandMapsToItsEngineCallAndExitsZero(string command, string call)
    {
        engine.RemoveResult = new([new RemovedProfile("abc", new SandboxRef(root, null), 10, true, [])]);
        Assert.Equal(0, Run(command.Split(' ')));
        Assert.StartsWith(call, Assert.Single(engine.Calls));
    }

    [Fact]
    public void StatusAndUninstallMapToTheirEngineCalls()
    {
        engine.StatusResult = new SandboxStatus(new SandboxRef(root, null), null, new SandboxState.Stopped(), 0, []);
        Assert.Equal(0, Run("status"));
        engine.UninstallResult = new UninstallReport(new([]), true, @"C:\data", @"C:\tools\sbx");
        Assert.Equal(0, Run("uninstall"));
        Assert.Equal(["status", "uninstall"], engine.Calls);
        Assert.Contains(@"C:\tools\sbx", Out);
    }

    [Fact]
    public void StartExitsWithTheShellsExitCode()
    {
        engine.ExitCode = 7;
        Assert.Equal(7, Run("start"));
        Assert.Equal(["prepare", "run"], engine.Calls);
    }

    [Fact]
    public void SbxExceptionPrintsOneErrorLineAndExitsOne()
    {
        engine.Throw = new StartRefused("no config file at X — run `sbx init` or pass `--config <file>`");
        Assert.Equal(1, Run("start"));
        Assert.Equal("error: no config file at X — run `sbx init` or pass `--config <file>`", Err.TrimEnd());
        Assert.DoesNotContain('\n', Err.TrimEnd());
    }

    [Fact]
    public void AnyOtherExceptionPrintsOneLineNamingTheLogWithoutAStackTrace()
    {
        engine.Throw = new InvalidOperationException("kaboom");
        Assert.Equal(1, Run("list"));
        string line = Err.TrimEnd();
        Assert.DoesNotContain('\n', line);
        Assert.Contains(@"C:\data\logs\sbx.log", line);
        Assert.DoesNotContain(" at ", line);
    }

    [Fact]
    public void AnotherSessionRunningPrintsTheNoticeWaitsOneSecondThenRuns()
    {
        engine.Plan = FakeEngine.NewPlan(new SandboxRef(root, null), another: true);
        Assert.Equal(0, Run("start"));
        Assert.Contains("sandbox already running. starting another session..", Err);
        Assert.Equal([TimeSpan.FromSeconds(1)], delays);
        Assert.Equal(["prepare", "run"], engine.Calls);
    }

    [Fact]
    public void StartWithThePendingInstallStepSaysSoFirst()
    {
        engine.Installed = false;
        Assert.Equal(0, Run("start"));
        Assert.StartsWith("finishing sbx setup...", Err);
        Assert.Equal(["prepare", "run"], engine.Calls);
    }

    [Fact]
    public void StartWhenInstalledSaysNothingAboutSetup()
    {
        Run("start");
        Assert.DoesNotContain("finishing sbx setup", Err);
    }

    [Fact]
    public void StartPrintsConfigWarnings()
    {
        engine.Plan = FakeEngine.NewPlan(new SandboxRef(root, null), false, "mount '.': target 'x' ignored");
        Run("start");
        Assert.Contains("warning: mount '.': target 'x' ignored", Err);
    }

    [Fact]
    public void AddressingDefaultsToTheCurrentFolderAndConfigOverridesOnlyTheFile()
    {
        string sub = Directory.CreateDirectory(Path.Combine(root, "sub")).FullName;
        Run("start");
        Run("stop", "sub", "--config", "ci.json");

        Assert.Equal(new SandboxRef(root, null), engine.Refs[0]);
        Assert.Equal(new SandboxRef(sub, Path.Combine(root, "ci.json")), engine.Refs[1]);
    }

    [Fact]
    public void AFileGivenAsThePathIsRefusedNamingTheConfigOption()
    {
        File.WriteAllText(Path.Combine(root, "ci.json"), "{}");
        Assert.Equal(1, Run("start", "ci.json"));
        Assert.Contains("--config", Err);
        Assert.DoesNotContain('\n', Err.TrimEnd());
        Assert.Empty(engine.Calls);
    }

    [Fact]
    public void ListShowsTheConfigOnlyWhenNotTheDefaultAndOrphans()
    {
        string other = Path.Combine(root, "other");
        engine.Listing =
        [
            new SandboxListing.Sandbox(new SandboxRef(root, null), new SandboxState.Running(2), DateTimeOffset.UtcNow),
            new SandboxListing.Sandbox(new SandboxRef(other, Path.Combine(other, "ci.json")), new SandboxState.FolderMissing(), null),
            new SandboxListing.OrphanProfile("deadbeef00", 2048),
        ];

        Run("list");

        var lines = Out.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("running (2 sessions)", lines[0]);
        Assert.DoesNotContain("config", lines[0]);
        Assert.Contains($"config {Path.Combine(other, "ci.json")}", lines[1]);
        Assert.Contains("folder missing", lines[1]);
        Assert.Contains("deadbeef00", lines[2]);
        Assert.Contains("orphan", lines[2]);
    }

    [Fact]
    public void StatusShowsPerSessionHostPidContainerPidAndProxyPort()
    {
        var r = new SandboxRef(root, null);
        engine.StatusResult = new SandboxStatus(r,
            new SandboxEntry("abc", root, r.EffectiveConfigPath, DateTimeOffset.UtcNow, ProfilePaths.For(@"C:\data\p\abc")),
            new SandboxState.Running(2), 4096,
            [
                new SessionInfo("s1", "abc", 100, DateTimeOffset.UtcNow, 200, 50123, "e1"),
                new SessionInfo("s2", "abc", 101, DateTimeOffset.UtcNow, 201, null, "e2"),
            ]);

        Run("status");

        Assert.Contains("sbx start PID 100, container PID 200, proxy port 50123", Out);
        Assert.Contains("sbx start PID 101, container PID 201, proxy port -", Out);
        Assert.Contains("4 KB", Out);
    }

    [Fact]
    public void RmPrintsTheProfileSizeAndTheLoginsNotice()
    {
        engine.RemoveResult = new([new RemovedProfile("abc", new SandboxRef(root, null), 3 * 1024 * 1024, true, [])]);
        Run("rm");
        Assert.Contains("3 MB", Out);
        Assert.Contains("logins made inside the sandbox go with it", Out);
    }

    [Fact]
    public void RmWithLockedFilesReportsAndExitsNonZero()
    {
        engine.RemoveResult = new([new RemovedProfile("abc", new SandboxRef(root, null), 10, false, [@"C:\data\p\abc\locked.db"])]);
        Assert.Equal(1, Run("rm"));
        Assert.Contains("locked.db", Err);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void BareSbxWithoutATerminalPrintsHelpAndExitsZero(bool input, bool outputIsTerminal)
    {
        (inputTerminal, outputTerminal) = (input, outputIsTerminal);
        Assert.Equal(0, Run());
        Assert.Contains("Usage:", Out);
        Assert.Equal(0, tuiRuns);
    }

    [Fact]
    public void BareSbxOnATerminalOpensTheTui()
    {
        (inputTerminal, outputTerminal) = (true, true);
        Assert.Equal(0, Run());
        Assert.Equal(1, tuiRuns);
    }

    [Fact]
    public void BareSbxOnATerminalSpawnsADueUpdateCheck()
    {
        (inputTerminal, outputTerminal) = (true, true);
        engine.UpdateCheckDue = true;
        Run();
        Assert.Equal(1, updateChecksSpawned);
    }

    [Fact]
    public void ContainerInitIsHiddenFromHelp()
    {
        Run("--help");
        Assert.Contains("start", Out);
        Assert.DoesNotContain("_container-init", Out);
    }

    [Fact]
    public void HelpListsUpdateAndHidesInstallAndUninstall()
    {
        Run("--help");
        var commands = Out.Split('\n').Select(l => l.Trim().Split(' ')[0]).ToHashSet();
        Assert.Contains("start", commands);
        Assert.Contains("update", commands);
        Assert.DoesNotContain("install", commands);
        Assert.DoesNotContain("uninstall", commands);
        Assert.DoesNotContain("_update-check", commands);
    }

    [Fact]
    public void VersionPrintsTheAssemblyVersionWithoutACommitHash()
    {
        Assert.Equal(0, Run("--version"));
        Assert.Matches(@"^\d+\.\d+\.\d+(-dev)?$", Out.Trim());
        Assert.Equal(CliVersion.Current, Out.Trim());
    }

    [Fact]
    public void UninstallOfASetupInstallNamesSettingsAppsAsTheNextStep()
    {
        engine.UninstallResult = new UninstallReport(new([]), true, @"C:\data", @"C:\Users\u\AppData\Local\sbx\current") { InstalledBySetup = true };
        Assert.Equal(0, Run("uninstall"));
        Assert.Contains("to remove sbx itself: Settings > Apps > sbx > Uninstall", Out);
        Assert.DoesNotContain("delete the install folder", Out);
    }

    [Fact]
    public void UninstallOfAZipInstallNamesTheFolderToDelete()
    {
        engine.UninstallResult = new UninstallReport(new([]), true, @"C:\data", @"C:\tools\sbx");
        Assert.Equal(0, Run("uninstall"));
        Assert.Contains(@"to finish, delete the install folder: C:\tools\sbx", Out);
        Assert.DoesNotContain("Settings > Apps", Out);
    }

    [Theory]
    [InlineData("start")]
    [InlineData("list")]
    [InlineData("status")]
    public void StartListAndStatusPrintTheUpdateNoticeOnStderr(string command)
    {
        engine.UpdateNotice = "sbx 0.1.4 is available (you have 0.1.3) - run 'sbx update'";
        engine.StatusResult = new SandboxStatus(new SandboxRef(root, null), null, new SandboxState.Stopped(), 0, []);
        Run(command);
        Assert.Contains("sbx 0.1.4 is available (you have 0.1.3) - run 'sbx update'", Err);
        Assert.DoesNotContain("is available", Out);
    }

    [Fact]
    public void StartPrintsTheUpdateNoticeBeforeTheSession()
    {
        engine.UpdateNotice = "sbx 0.1.4 is available (you have 0.1.3) - run 'sbx update'";
        engine.Session = () => { Assert.Contains("is available", Err); return 0; };
        Assert.Equal(0, Run("start"));
    }

    [Theory]
    [InlineData("init")]
    [InlineData("stop")]
    [InlineData("rm")]
    public void OtherCommandsNeverPrintTheNoticeNorCheck(string command)
    {
        engine.UpdateNotice = "sbx 0.1.4 is available (you have 0.1.3) - run 'sbx update'";
        engine.UpdateCheckDue = true;
        engine.RemoveResult = new([new RemovedProfile("abc", new SandboxRef(root, null), 10, true, [])]);
        Run(command);
        Assert.DoesNotContain("is available", Err);
        Assert.Equal(0, updateChecksSpawned);
    }

    [Fact]
    public void ADueCheckIsSpawnedInTheBackgroundNotRunInProcess()
    {
        engine.UpdateCheckDue = true;
        Run("list");
        Assert.Equal(1, updateChecksSpawned);
        Assert.DoesNotContain("check-update", engine.Calls);

        engine.UpdateCheckDue = false;
        Run("list");
        Assert.Equal(1, updateChecksSpawned);
    }

    [Fact]
    public void HiddenUpdateCheckRunsTheCheckAndExitsZero()
    {
        Assert.Equal(0, Run("_update-check"));
        Assert.Equal(["check-update"], engine.Calls);
        Assert.Equal("", Out + Err);
    }

    [Fact]
    public void UpdateUpToDate()
    {
        engine.UpdateOutcome = new UpdateResult("0.1.3", null);
        Assert.Equal(0, Run("update"));
        Assert.Equal("sbx 0.1.3 is up to date", Out.Trim());
    }

    [Fact]
    public void UpdateInstallsReportingProgress()
    {
        engine.UpdateOutcome = new UpdateResult("0.1.3", "0.1.4");
        engine.UpdateProgress = [50, 100];
        Assert.Equal(0, Run("update"));
        var lines = Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).ToList();
        Assert.Equal("updating sbx 0.1.3 -> 0.1.4", lines[0]);
        Assert.Contains("downloading 100%", lines);
        Assert.Equal("sbx 0.1.4 is installed - run sbx again to use it", lines[^1]);
    }

    [Fact]
    public void UpdateRefusalIsAnErrorLine()
    {
        engine.ThrowOn["update"] = new SbxException("2 sessions running - end them first (sbx stop, or exit the shells)");
        Assert.Equal(1, Run("update"));
        Assert.Equal("error: 2 sessions running - end them first (sbx stop, or exit the shells)", Err.Trim());
    }
}
