using System.Diagnostics;

namespace Sbx.SystemTests;

/// <summary>S50–S52, S96: sessions can't touch each other's processes; tokens; killing <c>sbx start</c> ends the container and leaves its session folder for the next start.</summary>
public sealed class ProcessTests(SystemSuite suite) : SystemTest(suite)
{
    static readonly Shell Cmd = new("cmd"), Bash = new("git-bash");

    [Fact]
    public void S50_ASessionCannotKillAnothersShell()
    {
        Suite.Require();
        string b = NewProject("b");
        SystemSuite.Configure(b, "git-bash");
        using var held = Hold(b, Bash);
        // Cygwin's fork/exec breaks the Windows parent chain, so ask B's bash for its Windows PID.
        held.Write("echo WINPID=$(cat /proc/$$/winpid)\n");
        uint bash = uint.Parse(held.WaitForMatch(@"^WINPID=(\d+)").Groups[1].Value);

        string a = NewProject("a");
        SystemSuite.Configure(a, "cmd");
        Sbx.Session(Cmd, a, [$"taskkill /F /PID {bash} >nul 2>&1 && echo PROBE taskkill OK || echo PROBE taskkill DENIED"])
            .ExpectCode(0).Expect(("taskkill", "DENIED"));
        SystemSuite.Configure(a, "git-bash");
        var r = Sbx.Session(Bash, a, [$"/usr/bin/kill -f -W {bash}; echo \"kill-rc-$?\""]).ExpectCode(0);
        string screen = Vt.Strip(r.Stdout);
        // msys kill exits 0 even when it fails; judge by its message (and, below, by B's bash still running).
        Assert.True(screen.Contains("couldn't open pid") || screen.Contains("Permission denied"), $"kill from A's git-bash:\n{screen}");

        Assert.True(HostProcesses.Alive(bash), "B's bash died");
        Finish(held, Bash).ExpectCode(0);
    }

    [Fact]
    public void S51_NothingIsElevatedAndEachSessionIsItsOwnAppContainer()
    {
        Suite.Require();
        string project = NewProject();
        SystemSuite.Configure(project, "cmd");
        using var one = Hold(project, Cmd);
        using var two = Hold(project, Cmd);

        var sids = new List<string>();
        foreach (var s in Sessions(project))
        {
            var host = HostProcesses.Token(s.Host) ?? throw new Xunit.Sdk.XunitException($"can't read sbx start {s.Host}'s token");
            Assert.False(host.Elevated, "sbx start is elevated");
            var inside = HostProcesses.Descendants(s.Container).Prepend(s.Container).ToList();
            var names = HostProcesses.Snapshot().ToDictionary(p => p.Pid, p => p.Name);
            var sessionSids = new HashSet<string>();
            foreach (uint pid in inside)
            {
                if (!HostProcesses.Alive(pid)) continue;
                var t = HostProcesses.Token(pid) ?? throw new Xunit.Sdk.XunitException($"can't read {names.GetValueOrDefault(pid)} {pid}'s token");
                Assert.False(t.Elevated, $"{names.GetValueOrDefault(pid)} {pid} is elevated");
                Assert.True(t.PackageSid is not null, $"{names.GetValueOrDefault(pid)} {pid} is not in an AppContainer");
                sessionSids.Add(t.PackageSid!);
            }
            sids.Add(Assert.Single(sessionSids));
        }
        Assert.Equal(2, sids.Count);
        Assert.NotEqual(sids[0], sids[1]);
        Finish(one, Cmd).ExpectCode(0);
        Finish(two, Cmd).ExpectCode(0);
    }

    [Fact]
    public void S52_KillingSbxStartEndsTheContainer()
    {
        Suite.Require();
        string project = NewProject();
        SystemSuite.Configure(project, "cmd");
        using var held = Hold(project, Cmd);
        var s = Assert.Single(Sessions(project));
        var inside = HostProcesses.Descendants(s.Container).Prepend(s.Container).ToList();

        using (var kill = Process.Start(new ProcessStartInfo("taskkill", $"/F /PID {s.Host}") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!)
            kill.WaitForExit();

        Assert.Empty(HostProcesses.WaitGone(inside, TimeSpan.FromSeconds(5)));
        Assert.Contains("stopped", ListLine(project));
    }

    [Fact]
    public void S96_AKilledSessionsFolderIsPrunedAtTheNextStart()
    {
        Suite.Require();
        string project = NewProject();
        SystemSuite.Configure(project, "cmd");
        using var held = Hold(project, Cmd);
        var s = Assert.Single(Sessions(project));
        var inside = HostProcesses.Descendants(s.Container).Prepend(s.Container).ToList();
        string folder = Assert.Single(Directory.GetDirectories(Path.Combine(ProfileOf(project)!, "s")));

        using (var kill = Process.Start(new ProcessStartInfo("taskkill", $"/F /PID {s.Host}") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!)
            kill.WaitForExit();
        Assert.Empty(HostProcesses.WaitGone(inside, TimeSpan.FromSeconds(5)));
        Assert.True(Directory.Exists(folder), "a killed session host can't delete its folder");

        Sbx.Session(Cmd, project, [Cmd.Ready()]).ExpectCode(0).Expect(("ready", "OK"));

        Assert.False(Directory.Exists(folder));
    }
}
