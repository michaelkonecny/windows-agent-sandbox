using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Win32;

namespace Sbx.SystemTests;

/// <summary>
/// S79–S85 (specs/distribution/tests.md): real Setup, update and uninstall of a test release (<c>sbx-systest</c>, its own
/// Apps entry and install root), updates from a local folder. Opt-in: <c>SBX_INSTALLER_TESTS=1</c>. One test, in order:
/// each step needs the state the previous one left.
/// </summary>
[Collection("system")]
public sealed class InstallerTests : IDisposable
{
    const string PackId = "sbx-systest";
    static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string InstallRoot = Path.Combine(LocalAppData, PackId);
    static readonly string Current = Path.Combine(InstallRoot, "current");
    static readonly string Exe = Path.Combine(Current, "sbx.exe");
    static readonly string Data = Path.Combine(LocalAppData, "sbxinst");
    static readonly string RealData = Path.Combine(LocalAppData, "sbx-data");
    const string AppsKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + PackId;

    public static string Notice =>
        $"sbx installer tests (SBX_INSTALLER_TESTS=1): build test releases, install them as '{PackId}' (an Apps entry and a user PATH " +
        $"entry, removed at the end), data folder {Data}";

    readonly string root = Directory.CreateTempSubdirectory("sbxinst-").FullName;
    readonly List<Process> held = [];
    bool started, realDataCreatedHere;

    /// <summary>Given to every process the test starts — never set on the test process, which other system tests share.</summary>
    static readonly Dictionary<string, string?> DataEnv = new() { ["SBX_DATA"] = Data };

    string Releases => Path.Combine(root, "releases");
    Dictionary<string, string?> Env => new(DataEnv) { ["SBX_UPDATE_SOURCE"] = Releases };

    [Fact]
    public void S79_S85_InstallUpdateUninstall()
    {
        if (Environment.GetEnvironmentVariable("SBX_INSTALLER_TESTS") != "1") Assert.Skip($"skipped — {Notice}");
        if (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            throw new InvalidOperationException("installer tests must run unprivileged");
        if (Directory.Exists(RealData)) Assert.Skip($"skipped — {RealData} exists; a hook that missed SBX_DATA could touch it");
        started = true;
        if (Directory.Exists(InstallRoot)) Uninstall();   // leftover from an aborted run
        Console.Error.WriteLine($"=== {Notice}");
        if (Directory.Exists(Data)) Directory.Delete(Data, recursive: true);

        BuildRelease("0.0.1");
        string setup = Directory.GetFiles(Releases, "*Setup.exe").Single();
        string setup001 = Path.Combine(root, Path.GetFileName(setup));
        File.Copy(setup, setup001);

        // S79: silent install
        RunChecked(DataEnv, setup001, "--silent");
        Assert.True(File.Exists(Exe), $"{Exe} missing after Setup");
        Assert.Equal(1, PathEntries());
        Assert.NotNull(Registry.CurrentUser.OpenSubKey(AppsKey));
        Assert.Equal("0.0.1", Sbx("--version").Stdout.Trim());
        Assert.True(File.Exists(Path.Combine(Data, "installed.json")), "the install hook didn't run the install step (or missed SBX_DATA)");
        realDataCreatedHere = Directory.Exists(RealData);
        Assert.False(realDataCreatedHere, $"a hook wrote {RealData}: SBX_DATA didn't reach it");

        // S80: Setup again
        RunChecked(DataEnv, setup001, "--silent");
        Assert.Equal(1, PathEntries());
        Assert.Equal("0.0.1", Sbx("--version").Stdout.Trim());

        // S81: update notice from the background check
        BuildRelease("0.0.2");
        File.Delete(Path.Combine(Data, "update-check.json"));
        Sbx("list").ExpectCode(0);
        Eventually(() => File.Exists(Path.Combine(Data, "update-check.json")) && File.ReadAllText(Path.Combine(Data, "update-check.json")).Contains("0.0.2"),
            TimeSpan.FromSeconds(10), "the background check didn't record 0.0.2");
        Assert.Contains("sbx 0.0.2 is available (you have 0.0.1) - run 'sbx update'", Sbx("list").Stderr);

        // S82: a running session refuses the update
        string project = Project("inst-a");
        var session = Hold(project);
        Eventually(() => Sbx("list").Stdout.Contains("running"), TimeSpan.FromSeconds(30), "the held session never showed as running");
        var refused = Sbx("update");
        Assert.Equal(1, refused.Code);
        Assert.Contains("running - end them first", refused.Stderr);
        session.StandardInput.WriteLine("exit 0");
        session.StandardInput.Close();
        Assert.True(session.WaitForExit(30_000), "the held session didn't end");
        Assert.Equal("0.0.1", Sbx("--version").Stdout.Trim());

        // S83: update applied
        var updated = Slow(TimeSpan.FromMinutes(10), "update");   // downloads and rebuilds a ~240 MB package
        Assert.True(updated.Code == 0, updated.Output);
        Assert.Contains("updating sbx 0.0.1 -> 0.0.2", updated.Stdout);
        var swap = Stopwatch.StartNew();
        Eventually(() => File.Exists(Exe) && Sbx("--version").Stdout.Trim() == "0.0.2", TimeSpan.FromSeconds(30), "sbx --version never said 0.0.2");
        Report($"swap after sbx update exited: {swap.Elapsed.TotalSeconds:F0} s");

        // S84: pending install step after the update
        var after = new SbxCli(Exe).Run(project, "echo PROBE s84 OK\r\nexit 0\r\n", Env, ["start"]);
        after.ExpectCode(0).Expect(("s84", "OK"));
        Assert.StartsWith("finishing sbx setup...", after.Stderr);

        // S85: uninstall leaves host files behind profile junctions
        string host = Directory.CreateDirectory(Path.Combine(root, "host-ssh")).FullName;
        File.WriteAllText(Path.Combine(host, "id_test"), "key");
        string linked = Project("inst-b", $$"""{ "mounts": [ { "source": ".", "mode": "rw" }, { "source": "{{host.Replace("\\", "/")}}", "target": "@profile/.ssh", "mode": "ro" } ], "shell": "cmd", "network": "none" }""");
        new SbxCli(Exe).Run(linked, "exit 0\r\n", Env, ["start"]).ExpectCode(0);
        Uninstall();
        Assert.False(Directory.Exists(InstallRoot), "install root still there");
        Assert.Equal(0, PathEntries());
        Assert.Null(Registry.CurrentUser.OpenSubKey(AppsKey));
        Assert.False(Directory.Exists(Data), $"{Data} still there");
        Assert.Equal("key", File.ReadAllText(Path.Combine(host, "id_test")));
    }

    void BuildRelease(string version)
    {
        string repo = Repo.Root() ?? throw new InvalidOperationException("repository not found");
        RunChecked(null, "python", Path.Combine(repo, "tools", "release.py"), "--pack-id", PackId, "--version", version, "--out", Releases);
    }

    SbxResult Sbx(params string[] args) => new SbxCli(Exe).Run(Path.GetTempPath(), null, Env, args);

    /// <summary>A command allowed longer than a session's 60 s; on timeout fails with what it printed so far.</summary>
    SbxResult Slow(TimeSpan limit, params string[] args)
    {
        var psi = new ProcessStartInfo(Exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string a in args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in Env) psi.Environment[k] = v;
        var clock = Stopwatch.StartNew();
        using var p = Process.Start(psi)!;
        var stdout = new System.Text.StringBuilder();
        var stderr = new System.Text.StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (stdout) stdout.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (stderr) stderr.AppendLine(e.Data); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        if (!p.WaitForExit(limit))
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            Assert.Fail($"sbx {string.Join(' ', args)} ran longer than {limit}\n--- stdout:\n{stdout}\n--- stderr:\n{stderr}");
        }
        p.WaitForExit();
        Report($"sbx {string.Join(' ', args)}: {clock.Elapsed.TotalSeconds:F0} s");
        return new SbxResult(args, p.ExitCode, stdout.ToString(), stderr.ToString());
    }

    static int PathEntries()
    {
        using var key = Registry.CurrentUser.OpenSubKey("Environment");
        string value = key?.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
        return value.Split(';').Count(e => string.Equals(e.TrimEnd('\\'), Current, StringComparison.OrdinalIgnoreCase));
    }

    string Project(string name, string config = """{ "mounts": [ { "source": ".", "mode": "rw" } ], "shell": "cmd", "network": "none" }""")
    {
        string dir = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        Directory.CreateDirectory(Path.Combine(dir, ".sandbox"));
        File.WriteAllText(Path.Combine(dir, ".sandbox", "config.json"), config);
        return dir;
    }

    /// <summary>A piped session kept open until the test writes <c>exit 0</c>.</summary>
    Process Hold(string project)
    {
        var psi = new ProcessStartInfo(Exe, "start")
        {
            WorkingDirectory = project, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var (k, v) in Env) psi.Environment[k] = v;
        var p = Process.Start(psi)!;
        p.OutputDataReceived += (_, _) => { };
        p.ErrorDataReceived += (_, _) => { };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        held.Add(p);
        return p;
    }

    /// <summary>A timing line in the test's output (shown with <c>--output Detailed</c>) and on stderr.</summary>
    static void Report(string line)
    {
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        Console.Error.WriteLine($"=== {line}");
    }

    static void Eventually(Func<bool> condition, TimeSpan limit, string failure)
    {
        var until = DateTime.UtcNow + limit;
        while (!condition())
        {
            if (DateTime.UtcNow > until) Assert.Fail(failure);
            Thread.Sleep(500);
        }
    }

    static void RunChecked(IDictionary<string, string?>? env, string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in env ?? new Dictionary<string, string?>()) psi.Environment[k] = v;
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        string stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"{exe} {string.Join(' ', args)} exited {p.ExitCode}\n{stdout.Result}\n{stderr}");
    }

    static void Uninstall()
    {
        string update = Path.Combine(InstallRoot, "Update.exe");
        if (File.Exists(update)) RunChecked(DataEnv, update, "uninstall", "--silent");   // the uninstall hook must see SBX_DATA
    }

    public void Dispose()
    {
        if (!started)   // skipped: touch nothing — other system tests may be using the machine
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
            return;
        }
        foreach (var p in held) { try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } p.Dispose(); }
        KeepLogs();
        try { Uninstall(); } catch (Exception e) { Console.Error.WriteLine($"=== uninstall in cleanup failed: {e.Message}"); }
        RemoveLeftovers();
        try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Velopack's and sbx's logs to <c>artifacts/system-test-logs/installer-&lt;time&gt;</c>, before the uninstall deletes them.</summary>
    static void KeepLogs()
    {
        if (Repo.Root() is not { } repo) return;
        string dest = Path.Combine(repo, "artifacts", "system-test-logs", $"installer-{DateTime.Now:yyyyMMdd-HHmmss}");
        foreach (string dir in new[] { InstallRoot, Path.Combine(Data, "logs") })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (string log in Directory.GetFiles(dir, "*.log"))
            {
                Directory.CreateDirectory(dest);
                try { File.Copy(log, Path.Combine(dest, Path.GetFileName(log)), overwrite: true); } catch (IOException) { }
            }
        }
    }

    /// <summary>Whatever a failed uninstall left: the PATH entry, the Apps key, the install root, the data folders this run made.</summary>
    void RemoveLeftovers()
    {
        using (var env = Registry.CurrentUser.OpenSubKey("Environment", writable: true))
        {
            string value = env?.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
            var kept = value.Split(';').Where(e => !string.Equals(e.TrimEnd('\\'), Current, StringComparison.OrdinalIgnoreCase)).ToList();
            if (kept.Count != value.Split(';').Length) env!.SetValue("Path", string.Join(';', kept), RegistryValueKind.ExpandString);
        }
        Registry.CurrentUser.DeleteSubKeyTree(AppsKey, throwOnMissingSubKey: false);
        foreach (string dir in realDataCreatedHere ? new[] { InstallRoot, Data, RealData } : [InstallRoot, Data])
            if (Directory.Exists(dir)) TempTreeDelete(dir);
    }

    /// <summary>Deletes a tree without following junctions (profiles link to host folders).</summary>
    static void TempTreeDelete(string dir)
    {
        foreach (var child in new DirectoryInfo(dir).EnumerateFileSystemInfos())
        {
            try
            {
                if (child is DirectoryInfo d && !d.Attributes.HasFlag(FileAttributes.ReparsePoint)) TempTreeDelete(d.FullName);
                else if (child is DirectoryInfo) Directory.Delete(child.FullName);
                else { child.Attributes = FileAttributes.Normal; child.Delete(); }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        try { Directory.Delete(dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
