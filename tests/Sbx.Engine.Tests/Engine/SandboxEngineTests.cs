using System.Net;
using System.Net.Sockets;
using Sbx.Engine;

namespace Sbx.Engine.Tests.EngineTests;

[Trait("Category", "integration")]
public sealed class SandboxEngineTests : IDisposable
{
    readonly EngineFixture f = new();
    SandboxEngine Engine => f.Engine;

    public void Dispose() => f.Dispose();

    static void OneLine(Exception e) => Assert.DoesNotContain('\n', e.Message);

    [Fact]
    public void PrepareStartRunsAPendingInstallStepThenContinues()
    {
        f.WriteConfig("""{ "mounts": [ { "source": ".", "mode": "rw" } ], "shell": "cmd" }""");
        Assert.False(Engine.IsInstalled);
        var plan = Engine.PrepareStart(f.Ref);
        Assert.True(Engine.IsInstalled);
        Assert.Equal(f.Project, plan.Config.ProjectFolder);
    }

    [Fact]
    public void APendingInstallStepOnAnUnsupportedHostIsRefusedAsThePlatformCheck()
    {
        f.WriteConfig("{}");
        f.PlatformSupported = false;
        var e = Assert.Throws<NotSupportedHost>(() => Engine.PrepareStart(f.Ref));
        OneLine(e);
        Assert.False(Engine.IsInstalled);
        Assert.Null(f.Launcher.SpawnedWith);
    }

    [Fact]
    public void PrepareStartWithoutAConfigNamesInitAndConfigOptionAndCreatesNothing()
    {
        f.MarkInstalled();
        var e = Assert.Throws<StartRefused>(() => Engine.PrepareStart(f.Ref));
        Assert.Contains("sbx init", e.Message);
        Assert.Contains("--config", e.Message);
        OneLine(e);
        Assert.False(Directory.Exists(f.Data.Profiles));
        Assert.Empty(Engine.List());
    }

    [Fact]
    public void PrepareStartOnAMissingFolderIsRefused()
    {
        f.MarkInstalled();
        var e = Assert.Throws<StartRefused>(() => Engine.PrepareStart(new SandboxRef(Path.Combine(f.Root, "nope"), null)));
        OneLine(e);
    }

    [Theory]
    [InlineData("{ nope", "invalid JSON")]
    [InlineData("""{ "mounts": [ { "source": "./missing" } ] }""", "./missing")]
    [InlineData("""{ "shell": "pwsh" }""", "pwsh")]
    [InlineData("""{ "shell": "cmd", "environment": { "TOKEN": { "file": "./no-token" } } }""", "TOKEN")]
    [InlineData("""{ "shell": "cmd", "environment": { "GH": { "env": "SBX_TEST_SURELY_UNSET" } } }""", "SBX_TEST_SURELY_UNSET")]
    public void PrepareStartRefusalsAreOneLineAndLaunchNothing(string config, string named)
    {
        f.ReadyToStart(config);
        var e = Assert.Throws<StartRefused>(() => Engine.PrepareStart(f.Ref));
        Assert.Contains(named, e.Message);
        OneLine(e);
        Assert.Null(f.Launcher.SpawnedWith);
    }

    [Fact]
    public void ShellFoundButUnreadableInTheSandboxIsRefused()
    {
        string perUser = Path.Combine(f.Root, "home", "pwsh", "pwsh.exe");
        f.Shells.Variables["PATH"] = Path.GetDirectoryName(perUser)!;
        f.Shells.Files.Add(perUser);
        f.ReadyToStart("""{ "shell": "pwsh" }""");

        var e = Assert.Throws<StartRefused>(() => Engine.PrepareStart(f.Ref));

        Assert.Contains("readable", e.Message);
        Assert.Contains("ro", e.Message);
    }

    [Fact]
    public void PrepareStartOnAnUnsupportedPlatformThrowsNotSupportedHost()
    {
        f.ReadyToStart();
        f.PlatformSupported = false;
        var e = Assert.Throws<NotSupportedHost>(() => Engine.PrepareStart(f.Ref));
        Assert.Contains("26100", e.Message);
    }

    [Fact]
    public void FirstStartCreatesEntryAndProfileBeforeTheChecksAndARefusalKeepsThem()
    {
        f.ReadyToStart("{ broken");
        Assert.Throws<StartRefused>(() => Engine.PrepareStart(f.Ref));

        var row = Assert.IsType<SandboxListing.Sandbox>(Assert.Single(Engine.List()));
        Assert.Equal(f.Project, row.Ref.ProjectFolder);
        Assert.Single(Directory.GetDirectories(f.Data.Profiles));
    }

    [Fact]
    public void PrepareStartReportsAnotherLiveSessionAndPassesWarnings()
    {
        f.ReadyToStart("""{ "mounts": [ { "source": ".", "target": "elsewhere" } ], "shell": "cmd" }""");
        var plan = Engine.PrepareStart(f.Ref);
        Assert.False(plan.AnotherSessionRunning);
        Assert.Single(plan.Warnings);

        using var session = new SessionRegistry(f.Data).Register(plan.Sandbox.Id, null);
        Assert.True(Engine.PrepareStart(f.Ref).AnotherSessionRunning);
    }

    [Theory]
    [InlineData("none", false)]
    [InlineData("claude-api-only", true)]
    [InlineData("all", false)]
    public void RunSessionStartsAProxyOnlyForClaudeApiOnlyAndCleansUp(string network, bool proxied)
    {
        f.ReadyToStart($$"""{ "mounts": [ { "source": ".", "mode": "rw" } ], "shell": "cmd", "network": "{{network}}" }""");
        var plan = Engine.PrepareStart(f.Ref);
        int liveDuringRun = -1;
        ushort? portDuringRun = null;
        f.Launcher.OnSpawn = () =>
        {
            var live = Engine.Status(f.Ref).Sessions;
            liveDuringRun = live.Count;
            portDuringRun = live.SingleOrDefault()?.ProxyPort;
            Task.Delay(20).ContinueWith(_ => f.Launcher.Process.Exit(6));
        };

        int code = Engine.RunSession(plan, CancellationToken.None);

        Assert.Equal(6, code);
        Assert.Equal(proxied ? 1 : 0, f.ProxiesStarted);
        Assert.Equal(1, liveDuringRun);
        Assert.Equal(proxied, portDuringRun is not null);
        if (portDuringRun is { } port)
        {
            Assert.Equal($"http://127.0.0.1:{port}", f.Launcher.Spec!.Environment["HTTPS_PROXY"]);
            Assert.Throws<SocketException>(() => { using var c = new TcpClient(); c.Connect(IPAddress.Loopback, port); });
        }
        Assert.Empty(Engine.Status(f.Ref).Sessions);
        Assert.Empty(Directory.GetFiles(f.Data.Sessions));
        Assert.NotNull(Engine.Status(f.Ref).Entry!.LastStart);
        Assert.Equal(Stdio.Inherit, f.Launcher.SpawnedWith);   // cmd attaches by inheriting the console
        Assert.Single(Directory.GetFiles(f.Data.Logs, "session-*.log"));
    }

    [Fact]
    public void RunSessionGivesTheSandboxNameAndWritesTheClaudeSettingsBeforeTheSpawn()
    {
        f.ReadyToStart("""{ "mounts": [ { "source": ".", "mode": "rw" } ], "shell": "cmd" }""");
        var plan = Engine.PrepareStart(f.Ref);
        string written = Path.Combine(plan.Sandbox.Profile.LocalAppData, "sbx", "claude-settings.json");
        bool writtenAtSpawn = false;
        f.Launcher.OnSpawn = () =>
        {
            writtenAtSpawn = File.Exists(written) && File.ReadAllText(written).Contains("[sbx:%s]");
            Task.Delay(20).ContinueWith(_ => f.Launcher.Process.Exit(0));
        };

        Engine.RunSession(plan, CancellationToken.None);

        var spec = f.Launcher.Spec!;
        Assert.Equal(Path.GetFileName(f.Ref.NormalizedFolder), spec.Environment["SBX_SANDBOX"]);
        Assert.True(writtenAtSpawn);
        Assert.Equal(written, spec.Environment["SBX_CLAUDE_SETTINGS"]);
        Assert.Contains("doskey claude=", spec.CommandLine);
        Assert.False(File.Exists(Path.Combine(plan.Sandbox.Profile.ClaudeConfig, "settings.json")));
    }

    [Fact]
    public void RunSessionMakesTheSessionFolderBeforeTheSpawnAndDeletesItAfterTheShellExits()
    {
        string hostSettings = Path.Combine(f.Root, "host-claude-settings.json");
        File.WriteAllText(hostSettings, """{ "statusLine": { "type": "command", "command": "echo SESSION" } }""");
        f.ReadyToStart($$"""
            {
              "mounts": [ { "source": ".", "mode": "rw" }, { "source": {{System.Text.Json.JsonSerializer.Serialize(hostSettings)}}, "target": "@session/claude/settings.json" } ],
              "shell": "cmd",
              "environment": { "CLAUDE_CONFIG_DIR": "@session/claude" }
            }
            """);
        var plan = Engine.PrepareStart(f.Ref);
        string? folder = null;
        bool linkedAtSpawn = false;
        f.Launcher.OnSpawn = () =>
        {
            folder = plan.Sandbox.Profile.SessionFolder(Engine.Status(f.Ref).Sessions.Single().SessionId);
            linkedAtSpawn = File.Exists(Path.Combine(folder, "claude", "settings.json"));
            Task.Delay(20).ContinueWith(_ => f.Launcher.Process.Exit(0));
        };

        Engine.RunSession(plan, CancellationToken.None);

        Assert.True(linkedAtSpawn);
        Assert.Equal(Path.Combine(folder!, "claude"), f.Launcher.Spec!.Environment["CLAUDE_CONFIG_DIR"]);
        Assert.Contains("echo SESSION", File.ReadAllText(Path.Combine(plan.Sandbox.Profile.LocalAppData, "sbx", "claude-settings.json")));
        Assert.False(Directory.Exists(folder));
        Assert.True(File.Exists(hostSettings));
    }

    [Fact]
    public void RunSessionDeletesTheSessionFolderWhenStopped()
    {
        f.ReadyToStart();
        var plan = Engine.PrepareStart(f.Ref);
        using var cts = new CancellationTokenSource();
        string? folder = null;
        f.Launcher.OnSpawn = () =>
        {
            folder = plan.Sandbox.Profile.SessionFolder(Engine.Status(f.Ref).Sessions.Single().SessionId);
            cts.CancelAfter(20);
        };

        Engine.RunSession(plan, cts.Token);

        Assert.True(f.Launcher.Process.Killed);
        Assert.NotNull(folder);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void RunSessionPrunesFoldersOfDeadSessionsAndKeepsALiveSessionsFolder()
    {
        f.ReadyToStart();
        var plan = Engine.PrepareStart(f.Ref);
        var (_, liveId) = f.FakeLiveSession(plan.Sandbox.Id);
        string live = Directory.CreateDirectory(plan.Sandbox.Profile.SessionFolder(liveId)).FullName;
        string dead = Directory.CreateDirectory(plan.Sandbox.Profile.SessionFolder("deadbeef0000")).FullName;
        f.Launcher.OnSpawn = () => Task.Delay(20).ContinueWith(_ => f.Launcher.Process.Exit(0));

        Engine.RunSession(plan, CancellationToken.None);

        Assert.False(Directory.Exists(dead));
        Assert.True(Directory.Exists(live));
    }

    [Fact]
    public void RunSessionWithoutAClaudeSettingsFileLeavesOutTheVariableAndTheMacroAndStillRuns()
    {
        f.ReadyToStart("""{ "mounts": [ { "source": ".", "mode": "rw" } ], "shell": "cmd" }""");
        var plan = Engine.PrepareStart(f.Ref);
        Directory.CreateDirectory(Path.Combine(plan.Sandbox.Profile.LocalAppData, "sbx", "claude-settings.json"));   // the write fails
        f.Launcher.OnSpawn = () => Task.Delay(20).ContinueWith(_ => f.Launcher.Process.Exit(0));

        Assert.Equal(0, Engine.RunSession(plan, CancellationToken.None));

        var spec = f.Launcher.Spec!;
        Assert.False(spec.Environment.ContainsKey("SBX_CLAUDE_SETTINGS"));
        Assert.DoesNotContain("doskey", spec.CommandLine);
        Assert.Contains("Claude status line not tagged", File.ReadAllText(Directory.GetFiles(f.Data.Logs, "session-*.log").Single()));
    }

    const string CmdWithCommand = """{ "mounts": [ { "source": ".", "mode": "rw" } ], "shell": "cmd", "command": "echo from-config" }""";

    void WriteSettings(string json)
    {
        Directory.CreateDirectory(f.Data.Root);
        File.WriteAllText(f.Data.Settings, json);
    }

    [Fact]
    public void ANonEmptyUserSettingsCommandReplacesTheConfigs()
    {
        f.ReadyToStart(CmdWithCommand);
        WriteSettings("""{ "command": "echo from-settings" }""");
        Assert.Equal(new LaunchCommand("echo from-settings", LaunchCommandSource.Settings), Engine.PrepareStart(f.Ref).Command);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("""{ "command": "" }""")]
    [InlineData("""{ "command": "  " }""")]
    public void WithoutAUserSettingsCommandTheConfigsApplies(string? settings)
    {
        f.ReadyToStart(CmdWithCommand);
        if (settings is not null) WriteSettings(settings);
        Assert.Equal(new LaunchCommand("echo from-config", LaunchCommandSource.Config), Engine.PrepareStart(f.Ref).Command);
    }

    [Fact]
    public void NeitherSettingsNorConfigCommandMeansNone()
    {
        f.ReadyToStart();
        Assert.Null(Engine.PrepareStart(f.Ref).Command);
    }

    [Fact]
    public void InvalidUserSettingsRefuseTheStartNamingTheFile()
    {
        f.ReadyToStart(CmdWithCommand);
        WriteSettings("{ nope");
        var e = Assert.Throws<StartRefused>(() => Engine.PrepareStart(f.Ref));
        OneLine(e);
        Assert.StartsWith($"settings file {f.Data.Settings}:", e.Message);
    }

    [Fact]
    public void WithConsoleInputTheSessionGetsTheLaunchCommandAndTheLogNamesOnlyItsSource()
    {
        f.ReadyToStart(CmdWithCommand);
        f.Console.InputIsConsole = true;

        Engine.RunSession(Engine.PrepareStart(f.Ref), CancellationToken.None);

        var spec = f.Launcher.Spec!;
        Assert.Equal("echo from-config", spec.Environment["SBX_COMMAND"]);
        Assert.EndsWith("& set \"SBX_COMMAND=\" & echo from-config", spec.CommandLine);
        string log = File.ReadAllText(Directory.GetFiles(f.Data.Logs, "session-*.log").Single());
        Assert.Contains("launch command from config", log);
        Assert.DoesNotContain("from-config", log);
    }

    [Fact]
    public void WithNonConsoleInputTheSessionGetsNoLaunchCommand()
    {
        f.ReadyToStart(CmdWithCommand);
        f.Console.InputIsConsole = false;

        Engine.RunSession(Engine.PrepareStart(f.Ref), CancellationToken.None);

        var spec = f.Launcher.Spec!;
        Assert.False(spec.Environment.ContainsKey("SBX_COMMAND"));
        Assert.DoesNotContain("SBX_COMMAND", spec.CommandLine);
        Assert.DoesNotContain("from-config", spec.CommandLine);
    }

    [Fact]
    public void SettingsOpenAndSaveRoundTripTheDataFoldersFile()
    {
        var doc = Engine.OpenSettings();
        Assert.Equal(f.Data.Settings, doc.Path);
        doc.Command = "claude";
        Engine.SaveSettings(doc);
        Assert.Equal("claude", UserSettings.Load(f.Data).Command);
        Assert.Equal("claude", Engine.OpenSettings().Command);
    }

    [Fact]
    public void RunSessionUsesTheVtRelayForGitBash()
    {
        f.ReadyToStart("""{ "mounts": [ { "source": ".", "mode": "rw" } ] }""");
        Engine.RunSession(Engine.PrepareStart(f.Ref), CancellationToken.None);
        Assert.Equal(Stdio.Pipes, f.Launcher.SpawnedWith);
        Assert.Contains("ptybridge.exe", f.Launcher.Spec!.CommandLine);
    }

    [Fact]
    public void RunSessionFailureNamesTheSessionLog()
    {
        f.ReadyToStart();
        var plan = Engine.PrepareStart(f.Ref);
        f.Launcher.OnSpawn = () => throw new ContainerException("boom");

        var e = Assert.Throws<SessionFailed>(() => Engine.RunSession(plan, CancellationToken.None));

        Assert.Contains("boom", e.Message);
        Assert.Contains(e.LogPath, e.Message);
        Assert.Contains("boom", File.ReadAllText(e.LogPath));
        Assert.Empty(Directory.GetFiles(f.Data.Sessions));
    }

    [Fact]
    public void StopWithNoSessionsIsANoOp()
    {
        Assert.Equal(new StopResult(0, 0), Engine.Stop(f.Ref));
        f.ReadyToStart();
        Engine.PrepareStart(f.Ref);
        Assert.Equal(new StopResult(0, 0), Engine.Stop(f.Ref));
    }

    [Fact]
    public void RemoveOnARunningSandboxStopsItFirst()
    {
        f.ReadyToStart();
        var plan = Engine.PrepareStart(f.Ref);
        var (host, _) = f.FakeLiveSession(plan.Sandbox.Id);

        var report = Engine.Remove(f.Ref);

        Assert.True(report.Complete);
        Assert.True(host.WaitForExit(5000));
        Assert.Empty(Engine.List());
        Assert.False(Directory.Exists(plan.Sandbox.Profile.Root));
    }

    [Fact]
    public void RemoveOrphanRemoveAllAndUninstall()
    {
        f.ReadyToStart();
        var plan = Engine.PrepareStart(f.Ref);
        string otherProject = Directory.CreateDirectory(Path.Combine(f.Root, "code", "other")).FullName;
        f.WriteConfig("""{ "shell": "cmd" }""", otherProject);
        Engine.PrepareStart(new SandboxRef(otherProject, null));
        Directory.CreateDirectory(Path.Combine(f.Data.Profiles, "orphan1"));
        Directory.CreateDirectory(Path.Combine(f.Data.Profiles, "orphan2"));

        var one = Engine.RemoveOrphan("orphan1");
        Assert.Equal("orphan1", Assert.Single(one.Profiles).ProfileId);
        Assert.True(Directory.Exists(plan.Sandbox.Profile.Root));
        Assert.True(Directory.Exists(Path.Combine(f.Data.Profiles, "orphan2")));
        Assert.Throws<SbxException>(() => Engine.RemoveOrphan(plan.Sandbox.Id));

        var all = Engine.RemoveAll();
        Assert.Equal(3, all.Profiles.Count);
        Assert.Empty(Engine.List());

        var uninstall = Engine.Uninstall();
        Assert.True(uninstall.DataFolderRemoved);
        Assert.False(Directory.Exists(f.Data.Root));
        Assert.Equal(f.Install.Folder, uninstall.InstallFolder);
        Assert.True(Directory.Exists(f.Install.Folder));
        Assert.True(File.Exists(Path.Combine(f.Project, ".sbx", "config.json")));
    }

    [Fact]
    public void ListShowsStatesAndOrphansAndStatusShowsSessionsAndSize()
    {
        f.ReadyToStart();
        var running = Engine.PrepareStart(f.Ref).Sandbox;
        string goneProject = Directory.CreateDirectory(Path.Combine(f.Root, "code", "gone")).FullName;
        f.WriteConfig("""{ "shell": "cmd" }""", goneProject);
        Engine.PrepareStart(new SandboxRef(goneProject, null));
        TempTree.Delete(goneProject);
        string stoppedProject = Directory.CreateDirectory(Path.Combine(f.Root, "code", "stopped")).FullName;
        f.WriteConfig("""{ "shell": "cmd" }""", stoppedProject);
        Engine.PrepareStart(new SandboxRef(stoppedProject, null));
        Directory.CreateDirectory(Path.Combine(f.Data.Profiles, "orphan1"));
        var (host1, _) = f.FakeLiveSession(running.Id, port: 50123, containerPid: 901);
        f.FakeLiveSession(running.Id);
        File.WriteAllBytes(Path.Combine(running.Profile.Temp, "blob"), new byte[2048]);

        var rows = Engine.List();

        SandboxState StateOf(string folder) => rows.OfType<SandboxListing.Sandbox>().Single(r => r.Ref.ProjectFolder == folder).State;
        Assert.Equal(new SandboxState.Running(2), StateOf(f.Project));
        Assert.Equal(new SandboxState.Stopped(), StateOf(stoppedProject));
        Assert.Equal(new SandboxState.FolderMissing(), StateOf(goneProject));
        Assert.Equal("orphan1", Assert.Single(rows.OfType<SandboxListing.OrphanProfile>()).ProfileId);

        var status = Engine.Status(f.Ref);
        Assert.Equal(2, status.Sessions.Count);
        var s = status.Sessions.Single(x => x.HostPid == (uint)host1.Id);
        Assert.Equal(901u, s.ContainerPid);
        Assert.Equal((ushort)50123, s.ProxyPort);
        Assert.Equal(2048, status.ProfileSizeBytes);
    }

    [Fact]
    public void InstallWarnsAboutMissingShellsAndRefusesUnsupportedHosts()
    {
        var warnings = Engine.Install();
        Assert.True(Engine.IsInstalled);
        Assert.Contains(warnings, w => w.Contains("pwsh"));
        Assert.Contains(warnings, w => w.Contains("powershell"));
        Assert.DoesNotContain(warnings, w => w.Contains("git-bash"));

        f.PlatformSupported = false;
        Assert.Throws<NotSupportedHost>(() => Engine.Install());
    }

    [Fact]
    public void InitScaffoldsAndRefusesAnExistingConfig()
    {
        string path = Engine.Init(f.Project);
        Assert.True(File.Exists(path));
        Assert.Throws<ConfigException>(() => Engine.Init(f.Project));
        Assert.Throws<SbxException>(() => Engine.Init(Path.Combine(f.Root, "nope")));
    }
}
