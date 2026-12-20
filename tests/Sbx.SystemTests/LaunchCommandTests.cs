using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Sbx.SystemTests;

/// <summary>S87–S90: the launch command — config <c>command</c>, user settings <c>command</c> (spec, Launch command; User settings).</summary>
public sealed class LaunchCommandTests(SystemSuite suite) : ConsoleTest(suite)
{
    public static TheoryData<string> Shells => Shell.Names;

    const string CountFile = "launch-count.txt";

    static string Settings => Path.Combine(SystemSuite.DataFolder, "settings.json");

    /// <summary>Prints <paramref name="marker"/> alone on a line and appends a line to <see cref="CountFile"/> in the project folder.</summary>
    static string Launched(Shell shell, string marker = "LAUNCHED") => shell.Name switch
    {
        "cmd" => $"echo {marker}& echo run>>{CountFile}",
        "git-bash" => $"echo {marker}; echo run >> {CountFile}",
        _ => $"'{marker}'; Add-Content {CountFile} run",
    };

    /// <summary>Joins two commands on one line in the shell's language.</summary>
    static string Then(Shell shell, string first, string second) => shell.Name == "cmd" ? $"{first} & {second}" : $"{first}; {second}";

    static string NestedShell(Shell shell) => shell.Name switch
    {
        "cmd" => "cmd",
        "git-bash" => "bash -i",
        _ => shell.Name,   // powershell / pwsh, without sbx's startup script
    };

    /// <summary>Text the nested shell shows once it reads input; never part of the typed command.</summary>
    static string NestedPrompt(Shell shell, string folder) => shell.Name switch
    {
        "cmd" => "Microsoft Windows",   // its banner
        "git-bash" => $"(sbx:{folder})",   // a fresh bash's own prompt, tagged by the inherited PROMPT_COMMAND
        _ => "PS C:",
    };

    static int Runs(string project) =>
        File.Exists(Path.Combine(project, CountFile)) ? File.ReadAllLines(Path.Combine(project, CountFile)).Count(l => l.Trim().Length > 0) : 0;

    static int FirstLine(string text, string line) => Regex.Match(text, $@"^{Regex.Escape(line)}\s*$", RegexOptions.Multiline) is { Success: true } m ? m.Index : -1;

    [Theory, MemberData(nameof(Shells))]
    public void S87_TheLaunchCommandRunsOnceBeforeTheFirstPrompt(string name)
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject("launch");
        string folder = Path.GetFileName(project);
        SystemSuite.Configure(project, name, command: Launched(shell));

        var c = Console(project);
        Enter(c, shell);
        int launched = FirstLine(c.Text, "LAUNCHED");
        Assert.True(launched >= 0, $"no LAUNCHED line:\n{c.Text}");
        int prompt = c.Text.IndexOf($"(sbx:{folder})", StringComparison.Ordinal);
        Assert.True(prompt < 0 || launched < prompt, $"LAUNCHED after the first prompt:\n{c.Text}");

        c.Line(shell.EnvSet("var", "SBX_COMMAND"));
        c.Expect(@"^PROBE var DENIED\s*$");
        c.Line(NestedShell(shell));
        c.ExpectText(NestedPrompt(shell, folder), SbxCli.SessionLimit);   // typed-ahead text could reach the starting shell, or be dropped
        c.Line("exit");
        c.ExpectText("SBX>", SbxCli.SessionLimit);   // back in the session's shell before typing on
        c.Line(shell.Calc(6, 7));
        c.Expect(@"^42\s*$");
        Exit(c);

        Assert.Equal(1, Runs(project));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S88_APipedSessionDoesNotRunTheLaunchCommand(string name)
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject("launchpipe");
        SystemSuite.Configure(project, name, command: Launched(shell));

        var result = Sbx.Session(shell, project, [shell.Ready()]).ExpectCode(0).Expect(("ready", "OK"));

        Assert.Equal(-1, FirstLine(result.Output, "LAUNCHED"));
        Assert.Equal(0, Runs(project));
    }

    [Fact]
    public void S89_TheUserSettingsCommandReplacesTheConfigs()
    {
        var shell = Suite.RequireShell("cmd");
        string project = NewProject("launchset");
        SystemSuite.Configure(project, "cmd", command: Launched(shell));
        try
        {
            File.WriteAllText(Settings, new JsonObject { ["command"] = Launched(shell, "FROMSETTINGS") }.ToJsonString());
            var c = Console(project);
            Enter(c, shell);
            Assert.True(FirstLine(c.Text, "FROMSETTINGS") >= 0, $"no FROMSETTINGS line:\n{c.Text}");
            Assert.Equal(-1, FirstLine(c.Text, "LAUNCHED"));
            Exit(c);

            File.WriteAllText(Settings, """{ "command": "" }""");
            var d = Console(project);
            Enter(d, shell);
            Assert.True(FirstLine(d.Text, "LAUNCHED") >= 0, $"no LAUNCHED line:\n{d.Text}");
            Exit(d);

            File.WriteAllText(Settings, "{ nope");
            var refused = Sbx.Session(shell, project, [shell.Ready()]).ExpectCode(1);
            Assert.Contains($"error: settings file {Settings}:", refused.Output);
            Assert.DoesNotContain("PROBE ready", refused.Output);
        }
        finally { File.Delete(Settings); }
    }

    [Theory, MemberData(nameof(Shells))]
    public void S90_ALaunchedClaudeGetsTheStatusLineExceptUnderCmd(string name)
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject("launchclaude");
        string folder = Path.GetFileName(project);
        string fake = Path.GetDirectoryName(Suite.FakeClaude)!;
        SystemSuite.Configure(project, name, moreMounts: new JsonArray(new JsonObject { ["source"] = fake, ["mode"] = "ro" }),
            command: Then(shell, shell.AppendPath(fake), "claude x"));

        var c = Console(project);
        Enter(c, shell);
        // Claude ran before the first prompt, so Enter's wait for SBX> already consumed its output: check the whole text.
        Assert.True(c.Text.Contains("ARG[x]"), $"no ARG[x]:\n{c.Text}");
        if (name == "cmd") Assert.DoesNotContain("STATUSLINE[", c.Text);   // spec, Known limitations: doskey macros apply to typed commands only
        else Assert.True(c.Text.Contains($"STATUSLINE[[sbx:{folder}]]"), $"no status line tag:\n{c.Text}");
        Exit(c);
    }
}
