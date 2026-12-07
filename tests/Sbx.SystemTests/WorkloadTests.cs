namespace Sbx.SystemTests;

/// <summary>S73–S75, per shell: standard git commands and a full-screen app, in sessions started from the CLI and from the TUI.</summary>
public sealed class WorkloadTests(SystemSuite suite) : ConsoleTest(suite)
{
    const int Cols = 400, Rows = 50;   // ConPtySession's default console size

    public static TheoryData<string> Shells => Shell.Names;

    [Theory, MemberData(nameof(Shells))]
    public void S73_GitWorksInTheSandbox(string name)
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject("git");
        Workload.Prepare(Suite, project, name);
        var c = Console(project);
        Enter(c, shell);

        Workload.Git(c, shell, Suite.Install, project);

        Exit(c);
    }

    [Theory, MemberData(nameof(Shells))]
    public void S74_AFullScreenAppRunsAndFollowsResizes(string name)
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject("app");
        string app = Workload.Prepare(Suite, project, name);
        var c = Console(project);
        Enter(c, shell);

        Workload.App(c, shell, app, Cols, Rows);

        EditLine(c);
        Exit(c);
    }

    [Theory, MemberData(nameof(Shells))]
    public void S75_TheSameFromATuiStartedSession(string name)
    {
        var shell = Suite.RequireShell(name);
        string project = NewProject("tui");
        string app = Workload.Prepare(Suite, project, name);
        int rows = Sbx.Run(Suite.Root, "list").ExpectCode(0).Stdout.Split('\n')
            .Count(l => l.Length > 0 && !l.StartsWith("no sandboxes", StringComparison.Ordinal));
        var tui = new ConPtySession(project, 80, 24, $"\"{Sbx.Exe}\"");
        try
        {
            tui.ExpectText("Sandboxes");
            for (int i = 0; i < rows; i++) tui.Type("\x1b[B");   // ↓ to + New sandbox, below every row
            tui.Type(ConPtySession.Enter);
            tui.ExpectText("New sandbox — Project folder");
            tui.Type(ConPtySession.Enter);   // the prefilled folder
            tui.ExpectText("Found ");
            tui.Type(ConPtySession.Enter);   // Use this one
            tui.ExpectText("New sandbox — Ready");
            tui.Type(ConPtySession.Enter);   // Start
            Thread.Sleep(shell.IsPowerShell ? 3000 : 2000);
            tui.Line(shell.SetPrompt());
            tui.ExpectText("SBX>", SbxCli.SessionLimit);

            Workload.App(tui, shell, app, 80, 24);
            Workload.Git(tui, shell, Suite.Install, project);

            tui.Line("exit 0");
            tui.ExpectText("Session ended (exit 0)", SbxCli.SessionLimit);
            tui.Type("\x03");   // Ctrl+C quits the TUI
            Assert.True(tui.WaitForExit(TimeSpan.FromSeconds(10)), "the TUI didn't exit");
            Assert.DoesNotContain("   at ", tui.Text);
        }
        finally { tui.Dispose(); }
    }
}
