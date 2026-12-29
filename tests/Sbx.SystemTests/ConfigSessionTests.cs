using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Sbx.SystemTests;

/// <summary>S20–S26, S94–S95: what the config puts into the session — environment, profile folders, profile and session mounts.</summary>
public sealed class ConfigSessionTests(SystemSuite suite) : SystemTest(suite)
{
    static readonly string[] ProfileVars = ["USERPROFILE", "HOME", "APPDATA", "LOCALAPPDATA", "TEMP"];

    [Fact]
    public void S20_EnvironmentValuesReachTheShellAndTheSourceFileStaysHidden()
    {
        Suite.Require();
        var shell = new Shell("cmd");
        string project = NewProject();
        string tokenFile = Path.Combine(Suite.Fixtures, $"token-{Guid.NewGuid():N}.txt"[..19]);
        File.WriteAllText(tokenFile, "  FILEVALUE42 \r\n");
        SystemSuite.Configure(project, "cmd", environment: new JsonObject
        {
            ["SBXSYS_PLAIN"] = "PLAINVALUE",
            ["SBXSYS_FILE"] = new JsonObject { ["file"] = tokenFile },
            ["SBXSYS_FROM"] = new JsonObject { ["env"] = "SBXSYS_HOST_VALUE" },
        });

        Sbx.Session(shell, project, [
            shell.EnvEquals("plain", "SBXSYS_PLAIN", "PLAINVALUE"),
            shell.EnvEquals("file", "SBXSYS_FILE", "FILEVALUE42"),
            shell.EnvEquals("env", "SBXSYS_FROM", "HOSTVALUE7"),
            shell.Read("source", tokenFile, "FILEVALUE42"),
        ], env: new Dictionary<string, string?> { ["SBXSYS_HOST_VALUE"] = "HOSTVALUE7" })
            .ExpectCode(0)
            .Expect(("plain", "OK"), ("file", "OK"), ("env", "OK"), ("source", "DENIED"));
    }

    [Fact]
    public void S21_TheStartProcessEnvironmentDoesNotLeakIn()
    {
        Suite.Require();
        var shell = new Shell("cmd");
        string project = NewProject();
        SystemSuite.Configure(project, "cmd");
        Sbx.Session(shell, project, [shell.EnvSet("leak", "SBXSYS_LEAK")], env: new Dictionary<string, string?> { ["SBXSYS_LEAK"] = "x" })
            .ExpectCode(0).Expect(("leak", "DENIED"));
    }

    [Fact]
    public void S22_ProfileVariablesPointIntoTheSandboxProfileAndAreWritable()
    {
        Suite.Require();
        var shell = new Shell("cmd");
        var seen = new List<Dictionary<string, string>>();
        var profiles = new List<string>();
        foreach (string stem in new[] { "one", "two" })
        {
            string project = NewProject(stem);
            SystemSuite.Configure(project, "cmd");
            var r = Sbx.Session(shell, project, [
                .. ProfileVars.Select(shell.Print),
                .. ProfileVars.Select(v => shell.WriteInEnvDir("w-" + v, v, "x")),
            ]).ExpectCode(0).Expect([.. ProfileVars.Select(v => ("w-" + v, "OK"))]);
            seen.Add(ProfileVars.ToDictionary(v => v, v => Regex.Match(Vt.Strip(r.Stdout), $"^{v}=(.*?)\\r?$", RegexOptions.Multiline).Groups[1].Value));
            profiles.Add(ProfileOf(project)!);
        }

        for (int i = 0; i < 2; i++)
            foreach (string v in ProfileVars)
                Assert.True(seen[i][v].StartsWith(profiles[i], StringComparison.OrdinalIgnoreCase), $"{v}={seen[i][v]}, profile {profiles[i]}");
        Assert.NotEqual(profiles[0], profiles[1], StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void S23_GetTempPathIsWritableInside()
    {
        Suite.Require();
        string project = NewProject();
        SystemSuite.Configure(project, "powershell");
        Sbx.Session(new Shell("powershell"), project, [
            "try { $t = [IO.Path]::GetTempPath(); Set-Content -LiteralPath (Join-Path $t 'sbxsys.txt') -Value x -ErrorAction Stop; " +
            "if (Test-Path -LiteralPath $t -PathType Container) { 'PROBE temp OK' } else { 'PROBE temp DENIED' } } catch { 'PROBE temp DENIED' }",
        ]).ExpectCode(0).Expect(("temp", "OK"));
    }

    [Fact]
    public void S24_AConfigChangeAppliesToTheNextSessionOnly()
    {
        Suite.Require();
        var shell = new Shell("cmd");
        string project = NewProject();
        SystemSuite.Configure(project, "cmd");
        string sibling = Path.Combine(Suite.Sibling, "sibling.txt");
        using var first = Launch(project, "@echo off\r\necho first-up\r\n", "start");
        first.WaitForOutput("first-up");

        SystemSuite.Configure(project, "cmd", moreMounts: new JsonArray(new JsonObject { ["source"] = Suite.Sibling, ["mode"] = "ro" }));
        Sbx.Session(shell, project, [shell.Read("second", sibling, "sibling")]).ExpectCode(0).Expect(("second", "OK"));

        first.Write(shell.Read("first", sibling, "sibling") + "\r\nexit 0\r\n");
        first.CloseInput();
        first.Finish().ExpectCode(0).Expect(("first", "DENIED"));
    }

    [Fact]
    public void S25_ReadOnlyFolderMountInTheProfile()
    {
        Suite.Require();
        var shell = new Shell("cmd");
        string project = NewProject();
        string keys = Directory.CreateDirectory(Path.Combine(Suite.Fixtures, $"ssh-{Guid.NewGuid():N}"[..10])).FullName;
        File.WriteAllText(Path.Combine(keys, "id_test"), "KEYMATERIAL");
        SystemSuite.Configure(project, "cmd", moreMounts: new JsonArray(
            new JsonObject { ["source"] = keys, ["target"] = "@profile/.ssh", ["mode"] = "ro" }));

        Sbx.Session(shell, project, [
            shell.Read("read", @"%USERPROFILE%\.ssh\id_test", "KEYMATERIAL"),
            shell.Write("write", @"%USERPROFILE%\.ssh\new", "x"),
        ]).ExpectCode(0).Expect(("read", "OK"), ("write", "DENIED"));
        Assert.False(File.Exists(Path.Combine(keys, "new")));
    }

    [Fact]
    public void S94_EachSessionGetsItsOwnSessionFolderGoneAfterItEnds()
    {
        Suite.Require();
        var shell = new Shell("cmd");
        string project = NewProject();
        SystemSuite.Configure(project, "cmd", environment: new JsonObject { ["SBXT_S"] = "@session/x" });
        using var first = Hold(project, shell);
        first.Write("mkdir \"%SBXT_S%\"\r\n(echo FROMFIRST)>\"%SBXT_S%\\a.txt\"\r\necho FIRSTS=%SBXT_S%\r\n");
        string firstValue = first.WaitForMatch(@"^FIRSTS=(.+?)\r?$").Groups[1].Value;

        var r = Sbx.Session(shell, project, [shell.Print("SBXT_S"), shell.Read("second-sees-first", @"%SBXT_S%\a.txt", "FROMFIRST")])
            .ExpectCode(0).Expect(("second-sees-first", "DENIED"));
        string secondValue = Regex.Match(Vt.Strip(r.Stdout), @"^SBXT_S=(.*?)\r?$", RegexOptions.Multiline).Groups[1].Value;
        Finish(first, shell, shell.Read("first-sees-own", @"%SBXT_S%\a.txt", "FROMFIRST")).ExpectCode(0).Expect(("first-sees-own", "OK"));

        string sessions = Path.Combine(ProfileOf(project)!, "s");
        Assert.StartsWith(sessions + @"\", firstValue, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(sessions + @"\", secondValue, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(firstValue, secondValue, StringComparer.OrdinalIgnoreCase);
        Assert.Empty(Directory.EnumerateFileSystemEntries(sessions));
    }

    [Fact]
    public void S95_ReadOnlyFolderMountInTheSessionFolder()
    {
        Suite.Require();
        var shell = new Shell("cmd");
        string project = NewProject();
        string cfg = Directory.CreateDirectory(Path.Combine(Suite.Fixtures, $"cfg-{Guid.NewGuid():N}"[..10])).FullName;
        File.WriteAllText(Path.Combine(cfg, "id_test"), "KEYMATERIAL");
        SystemSuite.Configure(project, "cmd",
            moreMounts: new JsonArray(new JsonObject { ["source"] = cfg, ["target"] = "@session/cfg", ["mode"] = "ro" }),
            environment: new JsonObject { ["SBXT_CFG"] = "@session/cfg" });

        Sbx.Session(shell, project, [
            shell.Read("read", @"%SBXT_CFG%\id_test", "KEYMATERIAL"),
            shell.Write("write", @"%SBXT_CFG%\new", "x"),
        ]).ExpectCode(0).Expect(("read", "OK"), ("write", "DENIED"));

        Assert.Equal("KEYMATERIAL", File.ReadAllText(Path.Combine(cfg, "id_test")));
        Assert.False(File.Exists(Path.Combine(cfg, "new")));
    }

    [Fact]
    public void S26_FileMountFollowsHostSavesAndIgnoresSandboxSaves()
    {
        Suite.Require();
        var shell = new Shell("cmd");
        string project = NewProject();
        string tool = Path.Combine(Suite.Fixtures, $"tool-{Guid.NewGuid():N}.json"[..15]);
        File.WriteAllText(tool, "VERSIONONE");
        SystemSuite.Configure(project, "cmd", moreMounts: new JsonArray(
            new JsonObject { ["source"] = tool, ["target"] = "@profile/tool.json" }));
        const string inside = @"%USERPROFILE%\tool.json";

        Sbx.Session(shell, project, [shell.Read("v1", inside, "VERSIONONE")]).ExpectCode(0).Expect(("v1", "OK"));

        string temp = tool + ".tmp";
        File.WriteAllText(temp, "VERSIONTWO");
        File.Move(temp, tool, overwrite: true);   // an editor's atomic save
        Sbx.Session(shell, project, [
            shell.Read("v2", inside, "VERSIONTWO"),
            @"(echo SANDBOXSAVE)>""%USERPROFILE%\tool.tmp"" & move /y ""%USERPROFILE%\tool.tmp"" """ + inside + @""" >nul",
            shell.Read("saved", inside, "SANDBOXSAVE"),
        ]).ExpectCode(0).Expect(("v2", "OK"), ("saved", "OK"));
        Assert.Equal("VERSIONTWO", File.ReadAllText(tool));

        Sbx.Session(shell, project, [shell.Read("again", inside, "VERSIONTWO")]).ExpectCode(0).Expect(("again", "OK"));
    }
}
