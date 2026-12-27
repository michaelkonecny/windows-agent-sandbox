using System.IO.Compression;
using System.Security.Principal;
using System.Text.Json.Nodes;

namespace Sbx.SystemTests;

/// <summary>
/// The installed tool and the fixtures, once per run. Opt-in (SBX_SYSTEM_TESTS=1): creates fixtures in temp and a host
/// secret in ~, runs sbx with its own data folder (SBX_DATA), uninstalls at the end. The user's %LOCALAPPDATA%\sbx is untouched.
/// </summary>
public sealed class SystemSuite : IDisposable
{
    public static string Notice =>
        "sbx system tests (SBX_SYSTEM_TESTS=1): create fixtures in temp and a host secret in ~, " +
        $"run sbx with its own data folder {DataFolder} (SBX_DATA), uninstall at the end";

    readonly string? skip;

    public SystemSuite()
    {
        if (Environment.GetEnvironmentVariable("SBX_SYSTEM_TESTS") != "1") { skip = $"skipped — {Notice}"; return; }
        if (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            throw new InvalidOperationException("system tests must run unprivileged (this process is elevated)");
        Console.Error.WriteLine($"=== {Notice}");

        Root = Directory.CreateTempSubdirectory("sbxsys-").FullName;
        string zip = Environment.GetEnvironmentVariable("SBX_ZIP") ?? Repo.NewestZip()
            ?? throw new InvalidOperationException("no artifacts/sbx-*.zip — run tools/package.py (or set SBX_ZIP)");
        Install = Path.Combine(Root, "install");
        ZipFile.ExtractToDirectory(zip, Install);
        Sbx = new SbxCli(Path.Combine(Install, "sbx.exe"));

        Wipe(DataFolder);
        Environment.SetEnvironmentVariable("SBX_DATA", DataFolder);   // every sbx the suite starts inherits it, typed ones included
        var install = Sbx.Run(Root, "install");
        if (install.Code != 0)
        {
            if (install.Stderr.Contains("unsupported host")) { skip = $"skipped — {install.Stderr.Trim()}"; return; }
            throw new InvalidOperationException($"sbx install failed: {install.Output}");
        }
        MissingShells = Shell.All.Where(s => install.Stderr.Contains($"shell {s.Name} (")).Select(s => s.Name).ToHashSet();

        Fixtures = Directory.CreateDirectory(Path.Combine(Root, "fx")).FullName;
        A = NewProject("sbxsys-a");
        B = NewProject("sbxsys-b");
        Sibling = Directory.CreateDirectory(Path.Combine(Fixtures, "sbxsys-sibling")).FullName;
        File.WriteAllText(Path.Combine(Sibling, "sibling.txt"), "sibling");
        HostSecretToken = "HOSTSECRET" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(HostSecret, HostSecretToken);
    }

    public string Root { get; } = "";
    public string Install { get; } = "";
    public SbxCli Sbx { get; } = new("sbx.exe");
    public string Fixtures { get; } = "";
    public string A { get; } = "";
    public string B { get; } = "";
    public string Sibling { get; } = "";
    public string HostSecretToken { get; } = "";
    public IReadOnlySet<string> MissingShells { get; } = new HashSet<string>();

    Lazy<string>? tuiProbe, fakeClaude, pipeProbe, roslynProbe;

    /// <summary>The test app (tests.md, Harness), published self-contained on first use.</summary>
    public string TuiProbe => (tuiProbe ??= new(() => Publish("Sbx.TuiProbe", "tuiprobe"))).Value;

    /// <summary>The stand-in Claude's <c>claude.exe</c> (tests.md, Harness), published self-contained on first use, alone in its folder.</summary>
    public string FakeClaude => (fakeClaude ??= new(() => Publish("Sbx.FakeClaude", "claude"))).Value;

    /// <summary>The pipe probe's <c>pipeprobe.exe</c> (tests.md, Harness), published framework-dependent on first use, alone in its folder.</summary>
    public string PipeProbe => (pipeProbe ??= new(() => Publish("Sbx.PipeProbe", "pipeprobe"))).Value;

    /// <summary>The Roslyn probe's <c>roslynprobe.exe</c> (tests.md, Harness), published framework-dependent on first use, alone in its folder.</summary>
    public string RoslynProbe => (roslynProbe ??= new(() => Publish("Sbx.RoslynProbe", "roslynprobe"))).Value;

    Lazy<string?>? realClaude;

    /// <summary>
    /// The host's <c>claude.exe</c> (tests.md, Harness: Real Claude), after <see cref="Require"/>. None → skips, naming it;
    /// with <c>SBX_REQUIRE_CLAUDE=1</c> fails instead.
    /// </summary>
    public string RequireClaude()
    {
        Require();
        if ((realClaude ??= new(FindClaude)).Value is { } exe) return exe;
        const string why = "no claude.exe on PATH — install Claude Code to run the real-Claude tests";
        if (Environment.GetEnvironmentVariable("SBX_REQUIRE_CLAUDE") == "1") throw new Xunit.Sdk.XunitException($"{why} (SBX_REQUIRE_CLAUDE=1)");
        Assert.Skip($"{why}; set SBX_REQUIRE_CLAUDE=1 to fail instead");
        throw new System.Diagnostics.UnreachableException();
    }

    static string? FindClaude()
    {
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string exe = Path.Combine(Environment.ExpandEnvironmentVariables(dir), "claude.exe");
            if (!File.Exists(exe)) continue;
            var psi = new System.Diagnostics.ProcessStartInfo(exe, "--version") { UseShellExecute = false, RedirectStandardOutput = true };
            using var p = System.Diagnostics.Process.Start(psi)!;
            string version = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit();
            Console.Error.WriteLine($"=== real Claude: {exe} ({version})");
            return exe;
        }
        return null;
    }

    string Publish(string projectName, string assembly)
    {
        string project = Path.Combine(Repo.Root() ?? throw new InvalidOperationException("repository not found"), "tests", projectName, projectName + ".csproj");
        string output = Path.Combine(Root, assembly);
        var psi = new System.Diagnostics.ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in new[] { "publish", project, "-c", "Release", "-r", "win-x64", "-o", output, "--nologo" }) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        string log = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        string exe = Path.Combine(output, assembly + ".exe");
        if (p.ExitCode != 0 || !File.Exists(exe)) throw new InvalidOperationException($"publishing {projectName} failed:\n{log}");
        return exe;
    }

    /// <summary>sbx's data folder for the run (tests.md, Rules): short, since profiles nest under it.</summary>
    public static string DataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sbxsys");
    public static string HostSecret => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "sbxsys-host-secret.txt");

    /// <summary>Skips the test when the suite is off or the host unsupported, naming why.</summary>
    public void Require()
    {
        if (skip is not null) Assert.Skip(skip);
    }

    /// <summary><see cref="Require"/>, and skips a shell sbx reported missing at install.</summary>
    public Shell RequireShell(string name)
    {
        Require();
        if (MissingShells.Contains(name)) Assert.Skip($"{name} not usable on this machine (sbx install reported it missing)");
        return new Shell(name);
    }

    public static string SecretToken(string project) => File.ReadAllText(Path.Combine(project, "secret.txt")).Trim();

    /// <summary>A project folder with a <c>secret.txt</c> holding a unique token, and no config yet.</summary>
    public string NewProject(string name)
    {
        string dir = Path.Combine(Fixtures, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "secret.txt"), $"TOKEN{Guid.NewGuid():N}"[..20]);
        return dir;
    }

    /// <summary>Writes <c>.sbx\config.json</c>: the project <c>rw</c>, the shell, the network, plus the optional keys given.</summary>
    public static string Configure(string project, string shell, string network = "none", JsonArray? moreMounts = null, JsonObject? environment = null,
        string? command = null, string[]? workarounds = null)
    {
        var mounts = new JsonArray(new JsonObject { ["source"] = ".", ["mode"] = "rw" });
        foreach (var m in moreMounts ?? []) mounts.Add(m!.DeepClone());
        var config = new JsonObject { ["mounts"] = mounts, ["shell"] = shell, ["network"] = network };
        if (environment is not null) config["environment"] = environment.DeepClone();
        if (command is not null) config["command"] = command;
        if (workarounds is not null) config["workarounds"] = new JsonArray([.. workarounds.Select(w => JsonValue.Create(w))]);
        string path = Path.Combine(project, ".sbx", "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, config.ToJsonString());
        return path;
    }

    /// <summary>Copies sbx's session logs to <c>artifacts\system-test-logs\&lt;time&gt;</c> — uninstall deletes them.</summary>
    static void KeepLogs()
    {
        string logs = Path.Combine(DataFolder, "logs");
        string? repo = Repo.Root();
        if (repo is null || !Directory.Exists(logs)) return;
        string keep = Directory.CreateDirectory(Path.Combine(repo, "artifacts", "system-test-logs", DateTime.Now.ToString("yyyyMMdd-HHmmss"))).FullName;
        foreach (string f in Directory.EnumerateFiles(logs)) File.Copy(f, Path.Combine(keep, Path.GetFileName(f)));
        Console.Error.WriteLine($"=== sbx session logs kept in {keep}");
    }

    public void Dispose()
    {
        if (Root.Length == 0) return;
        KeepLogs();
        try { if (File.Exists(Sbx.Exe)) Sbx.Run(Root, "uninstall"); }
        finally
        {
            File.Delete(HostSecret);
            Wipe(Root);
        }
    }

    /// <summary>Deletes a folder tree without following junctions.</summary>
    internal static void Wipe(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var child in new DirectoryInfo(dir).EnumerateFileSystemInfos())
        {
            try
            {
                if (child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    if (child is DirectoryInfo) Directory.Delete(child.FullName); else File.Delete(child.FullName);
                }
                else if (child is DirectoryInfo) Wipe(child.FullName);
                else
                {
                    child.Attributes = FileAttributes.Normal;
                    child.Delete();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        try { Directory.Delete(dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
