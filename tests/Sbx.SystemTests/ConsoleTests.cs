using System.Text.Json.Nodes;

namespace Sbx.SystemTests;

/// <summary>S53–S62, S76, S77, S91: <c>sbx start</c> typed into a real console (cmd hosted in a ConPTY).</summary>
public sealed class ConsoleTests(SystemSuite suite) : ConsoleTest(suite)
{
    public static TheoryData<string> Shells => Shell.Names;

    (string Project, Shell Shell) Project(string name, string network = "none")
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject("con");
        SystemSuite.Configure(project, name, network);
        return (project, shell);
    }

    [Fact]
    public void S53_Journey()
    {
        Suite.Require();
        string project = NewProject("journey");
        var c = Console(project);
        c.Line("sbx init");
        c.ExpectText("config created:");
        Enter(c, new Shell("git-bash"));
        c.Line(new Shell("git-bash").Calc(6, 7));
        c.Expect(@"^42\s*$");
        c.Line("exit 3");
        c.ExpectText(ConPtySession.HostPrompt, SbxCli.SessionLimit);
        c.Line("echo %errorlevel%");
        c.Expect(@"^3\s*$");
        Assert.DoesNotContain("   at ", c.Text);
    }

    [Theory, MemberData(nameof(Shells))]
    public void S54_LineEditing(string name)
    {
        var (project, shell) = Project(name);
        var c = Console(project);
        Enter(c, shell);
        EditLine(c);
        c.Type(ConPtySession.Up);
        c.ExpectText("echo abc");
        c.Type(ConPtySession.Enter);
        c.Expect(@"^abc\s*$");
        c.Type(shell.CompleteWindows() + ConPtySession.Tab);
        c.Expect(name == "git-bash" ? "/c/Windows" : @"C:\\Windows");
        c.Type(ConPtySession.Enter);
        c.Expect("(?i)System32");
        Exit(c);
        if (shell.IsPowerShell)   // PSReadLine saves history in the sandbox profile — no workaround needed
        {
            string history = Path.Combine(ProfileOf(project)!, @"AppData\Roaming\Microsoft\Windows\PowerShell\PSReadLine\ConsoleHost_history.txt");
            Assert.True(File.Exists(history), $"no PSReadLine history at {history}");
            Assert.Contains("echo abc", File.ReadAllText(history));
        }
    }

    [Theory, MemberData(nameof(Shells))]
    public void S55_CtrlCStopsTheCommandNotTheSession(string name)
    {
        var (project, shell) = Project(name);
        var c = Console(project);
        Enter(c, shell);
        c.Line(shell.LongRunning());
        Thread.Sleep(1500);
        c.Type(ConPtySession.CtrlC);
        c.ExpectText("SBX>");
        c.Line(shell.Calc(6, 7));
        c.Expect(@"^42\s*$");
        Exit(c);
    }

    [Theory, MemberData(nameof(Shells))]
    public void S56_ColourReachesTheTerminal(string name)
    {
        var (project, shell) = Project(name);
        var c = Console(project);
        Enter(c, shell);
        c.Line(shell.Colour("REDMARK"));
        c.Expect(name == "cmd" ? "REDMARK>" : @"^REDMARK\s*$");
        string raw = System.Text.Encoding.UTF8.GetString(c.Raw);
        int at = raw.LastIndexOf("REDMARK", StringComparison.Ordinal);
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(raw, @"\x1b\[(?:[0-9;]*;)?(?:[39]1|38;5;[19])m(?:\x1b\[[0-9;?]*[A-Za-z]|\s)*REDMARK"),
            $"no red REDMARK; raw before the last one: {raw[Math.Max(0, at - 80)..(at + 7)].Replace("\x1b", "ESC")}");
        Exit(c);
    }

    [Theory, MemberData(nameof(Shells))]
    public void S57_ResizeReachesTheShell(string name)
    {
        var (project, shell) = Project(name);
        var c = Console(project);
        Enter(c, shell);
        c.Resize(123, 41);
        Thread.Sleep(500);
        c.Line(shell.WidthQuery());
        c.Expect(@"\b123\b");
        Exit(c);
    }

    [Theory, MemberData(nameof(Shells))]
    public void S76_ThePromptShowsTheSandboxName(string name)
    {
        var (project, shell) = Project(name);
        string folder = Path.GetFileName(project);   // unique per test, so the sandbox name is the folder name
        var c = Console(project);
        c.Line("sbx start");
        c.ExpectText($"(sbx:{folder}) ", SbxCli.SessionLimit);
        c.Line(shell.Print("SBX_SANDBOX"));
        c.Expect($@"^SBX_SANDBOX={System.Text.RegularExpressions.Regex.Escape(folder)}\s*$");
        Exit(c);
    }

    [Theory, MemberData(nameof(Shells))]
    public void S77_ClaudesStatusLineShowsTheSandboxName(string name)
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject("claude");
        string folder = Path.GetFileName(project);
        var c = ClaudeSession(shell, project, []);
        c.ExpectText($"STATUSLINE[[sbx:{folder}]]");
        Exit(c);
    }

    [Theory, MemberData(nameof(Shells))]
    public void S77_ClaudesStatusLineKeepsTheUsersLineFromAHostClaudeFolder(string name)
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject("claude");
        string folder = Path.GetFileName(project);
        string hostClaude = Directory.CreateDirectory(project + "-host-claude").FullName;
        string hostSettings = Path.Combine(hostClaude, "settings.json");
        const string content = """{ "statusLine": { "type": "command", "command": "echo USERLINE" } }""";
        File.WriteAllText(hostSettings, content);

        var c = ClaudeSession(shell, project, [new JsonObject { ["source"] = hostClaude, ["target"] = "@profile/.claude", ["mode"] = "rw" }]);
        c.ExpectText($"STATUSLINE[USERLINE [sbx:{folder}]]");
        Exit(c);

        Assert.Equal(content, File.ReadAllText(hostSettings));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S78_RealClaudesStatusLineShowsTheSandboxName(string name)
    {
        var shell = Suite.RequireShell(name);
        string claude = Suite.RequireClaude();
        string project = NewProject("realclaude");
        string folder = Path.GetFileName(project);
        const string key = "sk-ant-api03-sbxsys-dummy-0000000000000000000000000000000000000000000000-AA";

        // Tests.md, Harness: Real Claude — seeded past the first-run screens, so no account, token or network is needed.
        string hostClaude = Directory.CreateDirectory(project + "-host-claude").FullName;
        File.WriteAllText(Path.Combine(hostClaude, ".claude.json"), new JsonObject
        {
            ["hasCompletedOnboarding"] = true,
            ["projects"] = new JsonObject { [project.Replace('\\', '/')] = new JsonObject { ["hasTrustDialogAccepted"] = true } },
            ["customApiKeyResponses"] = new JsonObject { ["approved"] = new JsonArray(key[^20..]), ["rejected"] = new JsonArray() },
        }.ToJsonString());
        string hostSettings = Path.Combine(hostClaude, "settings.json");
        const string settings = """{ "statusLine": { "type": "command", "command": "echo USERLINE" } }""";
        File.WriteAllText(hostSettings, settings);
        SystemSuite.Configure(project, name, moreMounts: new JsonArray(
                new JsonObject { ["source"] = Path.GetDirectoryName(claude), ["mode"] = "ro" },
                new JsonObject { ["source"] = hostClaude, ["target"] = "@profile/.claude", ["mode"] = "rw" }),
            environment: new JsonObject { ["ANTHROPIC_API_KEY"] = key, ["DISABLE_AUTOUPDATER"] = "1" });

        var c = Console(project);
        Enter(c, shell);
        c.Line("claude");
        // ConPTY may draw a space as a cursor move, which stripping VT drops — so the space is optional here.
        c.Expect($@"USERLINE\s*\[sbx:{System.Text.RegularExpressions.Regex.Escape(folder)}]", TimeSpan.FromSeconds(30));
        c.Line("/exit");
        c.ExpectText("SBX>", TimeSpan.FromSeconds(30));
        Exit(c);

        Assert.Equal(settings, File.ReadAllText(hostSettings));
    }

    /// <summary>A console in a session of <paramref name="project"/>, the stand-in Claude's folder appended to PATH, <c>claude x</c> run.</summary>
    ConPtySession ClaudeSession(Shell shell, string project, JsonNode[] mounts)
    {
        string fake = Path.GetDirectoryName(Suite.FakeClaude)!;
        SystemSuite.Configure(project, shell.Name, moreMounts: new JsonArray([new JsonObject { ["source"] = fake, ["mode"] = "ro" }, .. mounts]));
        var c = Console(project);
        Enter(c, shell);
        c.Line(shell.AppendPath(fake));
        c.ExpectText("SBX>");
        c.Line("claude x");
        c.ExpectText("ARG[x]");
        return c;
    }

    /// <summary>
    /// S91: the stand-in Claude's <c>--stp-probe</c> passes its thread ID to <c>SetThreadPriority</c>, as Claude Code's audio module does.
    /// With <c>claude-voice</c> the call fails as on the host; without, strict handle checks kill the probe with <c>0xC0000008</c>
    /// (cmd and PowerShell show it as -1073741816; bash maps it to a status of its own, so only "not 0" there).
    /// </summary>
    [Theory, MemberData(nameof(Shells))]
    public void S91_ClaudeVoiceMakesTheThreadIdHandleFailAsOnTheHost(string name)
    {
        var shell = Suite.RequireShell(name);
        string fake = Path.GetDirectoryName(Suite.FakeClaude)!;
        foreach (bool on in new[] { true, false })
        {
            string project = NewProject(on ? "voice-on" : "voice-off");
            SystemSuite.Configure(project, name, moreMounts: new JsonArray(new JsonObject { ["source"] = fake, ["mode"] = "ro" }),
                workarounds: on ? ["claude-voice"] : []);
            var c = Console(project);
            Enter(c, shell);
            c.Line(shell.AppendPath(fake));
            c.ExpectText("SBX>");
            c.Line("claude --stp-probe");
            c.ExpectText("ARG[--stp-probe]");
            if (on) c.ExpectText("STP[0,6]");   // before the exit line: Expect consumes the screen text it passes
            c.Line("echo EXIT=" + name switch { "cmd" => "%errorlevel%", "git-bash" => "$?", _ => "$LASTEXITCODE" });
            string exit = c.Expect(@"EXIT=(-?\d+)\s*$", TimeSpan.FromSeconds(30)).Groups[1].Value;
            if (on)
            {
                Assert.Equal("0", exit);
            }
            else
            {
                Assert.DoesNotContain("STP[", c.Text);
                if (name == "git-bash") Assert.NotEqual("0", exit);
                else Assert.Equal("-1073741816", exit);
            }
            Exit(c);
        }
    }

    [Theory, MemberData(nameof(Shells))]
    public void S58_TheHostConsoleIsRestored(string name)
    {
        var (project, shell) = Project(name);
        var c = Console(project);
        Enter(c, shell);
        Exit(c);
        EditLine(c);
    }

    [Fact]
    public void S59_FullScreenProgramsWorkInGitBash()
    {
        var (project, shell) = Project("git-bash");
        File.WriteAllLines(Path.Combine(project, "long.txt"), Enumerable.Range(1, 300).Select(i => $"row{i:D3}"));
        var c = Console(project);
        Enter(c, shell);
        c.Line("less long.txt");
        c.Expect(@"^row001\s*$");
        c.Expect(@"^row020\s*$");
        c.Type("q");
        c.ExpectText("SBX>");
        Assert.DoesNotContain("row299", c.Text);
        Exit(c);
    }

    [Fact]
    public void S86_ABareLineFeedKeepsTheColumnInGitBash()
    {
        var (project, shell) = Project("git-bash");
        var c = Console(project);
        Enter(c, shell);
        // One write, so the console draws row 5 once, in its final state. The command line itself never contains abcdXYgh.
        c.Line(@"stty -onlcr; printf '\033[2J\033[5;1Habcdefgh\033[4;5H\nXY\033[8;1H'; stty onlcr");
        c.Expect(@"abcdXYgh");
        Assert.DoesNotContain("XYcdefgh", c.Text);
        c.ExpectText("SBX>");
        Exit(c);
    }

    [Fact]
    public void S60_ASecondConsoleGetsAnotherSession()
    {
        var (project, shell) = Project("cmd");
        var first = Console(project);
        Enter(first, shell);
        var second = Console(project);
        second.Line("sbx start");
        second.ExpectText("sandbox already running. starting another session..", SbxCli.SessionLimit);
        Thread.Sleep(1500);
        second.Line(shell.SetPrompt());
        second.ExpectText("SBX>", SbxCli.SessionLimit);

        first.Line(shell.Calc(6, 7));
        first.Expect(@"42");
        second.Line(shell.Calc(7, 8));
        second.Expect(@"56");
        Assert.Equal(2, Sessions(project).Count);

        Exit(first);
        second.Line(shell.Calc(8, 9));
        second.Expect(@"72");
        Assert.Single(Sessions(project));
        Exit(second);
    }

    [Fact]
    public void S61_ClosingTheConsoleEndsTheContainer()
    {
        var (project, shell) = Project("cmd");
        var c = Console(project);
        Enter(c, shell);
        c.Line(shell.BackgroundChild());
        c.ExpectText("SBX>");
        Thread.Sleep(500);
        var s = Assert.Single(Sessions(project));
        var pids = HostProcesses.Descendants(s.Container).Prepend(s.Container).Append(s.Host).ToList();
        Assert.True(pids.Count >= 4, $"want sbx start, container, shell and child; got {pids.Count}");

        c.CloseConsole();

        Assert.Empty(HostProcesses.WaitGone(pids, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void S62_StopFromOutsideGivesTheConsoleBack()
    {
        var (project, shell) = Project("git-bash");
        var c = Console(project);
        Enter(c, shell);

        Sbx.Run(project, "stop").ExpectCode(0);

        c.ExpectText(ConPtySession.HostPrompt, TimeSpan.FromSeconds(10));
        EditLine(c);
    }
}
