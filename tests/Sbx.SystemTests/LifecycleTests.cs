using System.Text.Json.Nodes;

namespace Sbx.SystemTests;

/// <summary>S1–S15: install, init, start, stop, list, rm, uninstall.</summary>
public sealed class LifecycleTests(SystemSuite suite) : SystemTest(suite)
{
    static string Marker => Path.Combine(SystemSuite.DataFolder, "installed.json");
    static string ProfilesRoot => Path.Combine(SystemSuite.DataFolder, "p");

    [Fact]
    public void S01_InstallFromAnUnprivilegedShellIsIdempotent()
    {
        Suite.Require();
        Sbx.Run(Suite.Root, "install").ExpectCode(0);
        Sbx.Run(Suite.Root, "install").ExpectCode(0);
        Assert.Single(Directory.GetFiles(SystemSuite.DataFolder, "installed*"));
        Assert.False(File.Exists(Path.Combine(Suite.Install, "git", "post-install.bat")));
    }

    [Fact]
    public void S02_StartBeforeInstallFinishesSetupFirst()
    {
        Suite.Require();
        string project = NewProject();
        SystemSuite.Configure(project, "cmd");
        string aside = Marker + ".aside";
        File.Move(Marker, aside);
        try
        {
            var r = Sbx.Session(new Shell("cmd"), project, ["echo PROBE s02 OK"]).ExpectCode(0).Expect(("s02", "OK"));
            Assert.StartsWith("finishing sbx setup...", r.Stderr);
            Assert.True(File.Exists(Marker));
        }
        finally
        {
            if (!File.Exists(Marker)) File.Move(aside, Marker);
            else File.Delete(aside);
        }
    }

    [Fact]
    public void S03_InitScaffoldsTheDefaultsAndRefusesToOverwrite()
    {
        Suite.Require();
        string project = NewProject();
        Sbx.Run(project, "init").ExpectCode(0);
        string path = Path.Combine(project, ".sandbox", "config.json");
        var config = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal(".", config["mounts"]![0]!["source"]!.GetValue<string>());
        Assert.Equal("rw", config["mounts"]![0]!["mode"]!.GetValue<string>());
        Assert.Equal("git-bash", config["shell"]!.GetValue<string>());
        Assert.Equal("none", config["network"]!.GetValue<string>());

        byte[] before = File.ReadAllBytes(path);
        Sbx.Run(project, "init").ExpectError("already exists");
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void S04_StartWithoutAConfigPointsToInitAndCreatesNothing()
    {
        Suite.Require();
        string project = NewProject();
        var profilesBefore = Directory.Exists(ProfilesRoot) ? Directory.GetFileSystemEntries(ProfilesRoot).Length : 0;
        Sbx.Session(new Shell("cmd"), project, []).ExpectError("sbx init", "--config");
        Assert.Null(ListLine(project));
        Assert.Equal(profilesBefore, Directory.Exists(ProfilesRoot) ? Directory.GetFileSystemEntries(ProfilesRoot).Length : 0);
    }

    [Fact]
    public void S05_StartOnAPathThatDoesNotExist()
    {
        Suite.Require();
        Sbx.Run(Suite.Root, "start", Path.Combine(Suite.Fixtures, "no-such-folder")).ExpectError("no-such-folder");
    }

    [Fact]
    public void S06_FirstStartRunsTheSessionAndCreatesTheSandbox()
    {
        Suite.Require();
        string project = NewProject();
        Sbx.Run(project, "init").ExpectCode(0);
        var r = Sbx.Run(project, "echo first\nexit 3\n", (IDictionary<string, string?>?)null, "start");
        r.ExpectCode(3);

        string line = ListLine(project) ?? throw new Xunit.Sdk.XunitException("sandbox not listed");
        Assert.Contains("stopped", line);
        Assert.DoesNotContain("last start never", line);
        string profile = ProfileOf(project)!;
        foreach (string sub in new[] { @"AppData\Roaming", @"AppData\Local\Temp", @"AppData\LocalLow", "Desktop", "Documents", "Downloads", ".claude" })
            Assert.True(Directory.Exists(Path.Combine(profile, sub)), sub);
    }

    [Fact]
    public void S07_SameFolderTwoConfigsAreTwoSandboxes()
    {
        Suite.Require();
        string project = NewProject();
        SystemSuite.Configure(project, "cmd");
        string other = Path.Combine(project, "ci.json");
        File.Copy(Path.Combine(project, ".sandbox", "config.json"), other);

        Sbx.Session(new Shell("cmd"), project, []).ExpectCode(0);
        Sbx.Session(new Shell("cmd"), project, [], config: other).ExpectCode(0);

        var lines = Sbx.Run(Suite.Root, "list").Stdout.Split('\n').Where(l => l.StartsWith(project + "  ", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Single(lines, l => l.Contains("config " + other, StringComparison.OrdinalIgnoreCase));
        Assert.NotEqual(ProfileOf(project), ProfileOf(project, other));
    }

    [Fact]
    public void S08_StopEndsTheSessionAndItsBackgroundChildren()
    {
        Suite.Require();
        string project = NewProject();
        SystemSuite.Configure(project, "cmd");
        var shell = new Shell("cmd");
        using var session = Launch(project, $"{shell.BackgroundChild()}\r\necho bg started\r\nfor /l %i in (1,0,2) do @rem\r\n", "start");
        session.WaitForOutput("bg started");

        var sessions = Sessions(project);
        var s = Assert.Single(sessions);
        var pids = new List<uint> { s.Host, s.Container };
        pids.AddRange(HostProcesses.Descendants(s.Container));
        Assert.True(pids.Count >= 4, $"want host, container, shell and child; got {pids.Count}");

        Sbx.Run(project, "stop").ExpectCode(0);

        Assert.Empty(HostProcesses.WaitGone(pids, TimeSpan.FromSeconds(5)));
        Assert.Contains("stopped", ListLine(project));
        Assert.Empty(Sessions(project));
    }

    [Fact]
    public void S09_RmDeletesProfileAndEntryAndKeepsProjectFiles()
    {
        Suite.Require();
        string project = NewProject();
        SystemSuite.Configure(project, "cmd");
        Sbx.Session(new Shell("cmd"), project, []).ExpectCode(0);
        string profile = ProfileOf(project)!;
        var before = Snapshot(project);

        var r = Sbx.Run(project, "rm").ExpectCode(0);

        Assert.Matches(@"\(\d+(\.\d)? (B|KB|MB|GB)\)", r.Stdout);
        Assert.Contains("logins made inside the sandbox go with it", r.Stdout);
        Assert.False(Directory.Exists(profile));
        Assert.False(File.Exists(profile + ".json"));
        Assert.Null(ListLine(project));
        Assert.Equal(before, Snapshot(project));
    }

    [Fact]
    public void S10_RmWorksWhenTheProjectFolderIsGone()
    {
        Suite.Require();
        string project = NewProject();
        SystemSuite.Configure(project, "cmd");
        Sbx.Session(new Shell("cmd"), project, []).ExpectCode(0);
        SystemSuite.Wipe(project);
        Sbx.Run(Suite.Root, "rm", project).ExpectCode(0);
        Assert.Null(ListLine(project));
    }

    [Fact]
    public void S11_RmLeavesLinkedHostSourcesIntact()
    {
        Suite.Require();
        string project = NewProject();
        string hostDir = Directory.CreateDirectory(Path.Combine(Suite.Fixtures, $"linked-{Guid.NewGuid():N}"[..14])).FullName;
        File.WriteAllText(Path.Combine(hostDir, "key"), "keep-dir");
        string hostFile = Path.Combine(Suite.Fixtures, $"tool-{Guid.NewGuid():N}.json"[..15]);
        File.WriteAllText(hostFile, "keep-file");
        SystemSuite.Configure(project, "cmd", moreMounts: new JsonArray(
            new JsonObject { ["source"] = hostDir, ["target"] = "@profile/.ssh", ["mode"] = "ro" },
            new JsonObject { ["source"] = hostFile, ["target"] = "@profile/tool.json" }));
        Sbx.Session(new Shell("cmd"), project, []).ExpectCode(0);

        Sbx.Run(project, "rm").ExpectCode(0);

        Assert.Equal("keep-dir", File.ReadAllText(Path.Combine(hostDir, "key")));
        Assert.Equal("keep-file", File.ReadAllText(hostFile));
    }

    [Fact]
    public void S12_ListShowsRunningStoppedFolderMissingAndOrphans()
    {
        Suite.Require();
        var shell = new Shell("cmd");
        string running = NewProject("running"), stopped = NewProject("stopped"), gone = NewProject("gone"), orphan = NewProject("orphan");
        foreach (string p in new[] { running, stopped, gone, orphan }) SystemSuite.Configure(p, "cmd");
        foreach (string p in new[] { stopped, gone, orphan }) Sbx.Session(shell, p, []).ExpectCode(0);
        string orphanProfile = ProfileOf(orphan)!;
        File.Delete(orphanProfile + ".json");
        SystemSuite.Wipe(gone);
        using var s1 = Launch(running, "echo one\r\nfor /l %i in (1,0,2) do @rem\r\n", "start");
        s1.WaitForOutput("one");
        using var s2 = Launch(running, "echo two\r\nfor /l %i in (1,0,2) do @rem\r\n", "start");
        s2.WaitForOutput("two");

        var list = Sbx.Run(Suite.Root, "list").ExpectCode(0).Stdout;
        try
        {
            Assert.Contains("running (2 sessions)", ListLine(running));
            Assert.Contains("stopped", ListLine(stopped));
            Assert.Contains("folder missing", ListLine(gone));
            Assert.Contains($"orphaned profile {Path.GetFileName(orphanProfile)}", list);
        }
        finally { Sbx.Run(running, "stop"); }
    }

    [Fact]
    public void S13_ADeletedEntryComesBackWithTheSameProfile()
    {
        Suite.Require();
        string project = NewProject();
        SystemSuite.Configure(project, "cmd");
        var shell = new Shell("cmd");
        Sbx.Session(shell, project, ["echo marker>\"%USERPROFILE%\\marker.txt\""]).ExpectCode(0);
        string profile = ProfileOf(project)!;
        Assert.True(File.Exists(Path.Combine(profile, "marker.txt")));
        File.Delete(profile + ".json");

        Sbx.Session(shell, project, []).ExpectCode(0);

        Assert.True(File.Exists(profile + ".json"));
        Assert.Equal(profile, ProfileOf(project));
        Assert.True(File.Exists(Path.Combine(profile, "marker.txt")));
    }

    [Fact]
    public void S14_RmAllRemovesEverySandboxAndOrphans()
    {
        Suite.Require();
        string project = NewProject();
        SystemSuite.Configure(project, "cmd");
        Sbx.Session(new Shell("cmd"), project, []).ExpectCode(0);
        Directory.CreateDirectory(Path.Combine(ProfilesRoot, "deadbeef00"));

        Sbx.Run(Suite.Root, "rm", "--all").ExpectCode(0);

        Assert.Contains("no sandboxes.", Sbx.Run(Suite.Root, "list").Stdout);
        Assert.Empty(Directory.GetFileSystemEntries(ProfilesRoot));
    }

    [Fact]
    public void S15_UninstallRemovesTheDataFolderAndNamesTheInstallFolder()
    {
        Suite.Require();
        string project = NewProject();
        SystemSuite.Configure(project, "cmd");
        Sbx.Session(new Shell("cmd"), project, []).ExpectCode(0);

        var r = Sbx.Run(Suite.Root, "uninstall").ExpectCode(0);

        Assert.False(Directory.Exists(SystemSuite.DataFolder));
        Assert.Contains($"to finish, delete the install folder: {Suite.Install}", r.Stdout);   // a zip install, not Setup's
        Assert.True(Directory.Exists(Suite.Install));
        Sbx.Run(Suite.Root, "install").ExpectCode(0);   // later tests need it installed
    }

    static Dictionary<string, string> Snapshot(string dir) =>
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(dir, f), f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))));
}
