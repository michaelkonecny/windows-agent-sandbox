namespace Sbx.SystemTests;

/// <summary>S64: the installed TUI in an 80×24 ConPTY, driven by keystrokes: pending install step, new sandbox, start, remove.</summary>
public sealed class TuiTests(SystemSuite suite) : SystemTest(suite)
{
    const string Right = "\x1b[C", CtrlC = "\u0003", Delete = "\x1b[3~";

    [Fact]
    public void S64_SetupNewSandboxStartRemove()
    {
        Suite.Require();
        Sbx.Run(Suite.Root, "uninstall").ExpectCode(0);
        string project = NewProject("tui");
        var shell = new Shell("git-bash");
        var tui = new ConPtySession(project, 80, 24, $"\"{Sbx.Exe}\"");
        try
        {
            tui.ExpectText("Sandboxes", TimeSpan.FromSeconds(60));   // the pending install step runs at launch
            Thread.Sleep(1000);
            if (tui.Text.Contains("Setup finished, with warnings"))   // e.g. pwsh missing; drawn over the main screen
            {
                tui.Type(ConPtySession.Enter);
                Thread.Sleep(500);
            }

            tui.Type(ConPtySession.Enter);   // + New sandbox
            tui.ExpectText("New sandbox — Project folder");
            tui.Type(ConPtySession.Enter);   // the prefilled folder
            tui.ExpectText("No .sandbox/config.json");
            tui.Type(ConPtySession.Enter);   // Initialize a new config
            tui.ExpectText("New sandbox — Ready");
            Assert.True(File.Exists(Path.Combine(project, ".sandbox", "config.json")));
            tui.Type(ConPtySession.Enter);   // Start

            Thread.Sleep(2000);   // the shell takes the terminal
            tui.Line(shell.SetPrompt());
            tui.ExpectText("SBX>", SbxCli.SessionLimit);
            tui.Line(shell.Calc(6, 7));
            tui.ExpectText("42");
            tui.Line("exit 0");
            tui.ExpectText("stopped", SbxCli.SessionLimit);   // the row, drawn above the status line
            tui.ExpectText("Session ended (exit 0)");

            tui.Type("s");
            tui.ExpectText("Sandbox settings —");
            tui.ExpectText("git-bash — Git Bash");
            tui.Type("\x1b");
            Thread.Sleep(500);   // a lone Esc is told from a sequence by a pause
            tui.ExpectText("Sandboxes");

            tui.Type(Delete);
            tui.ExpectText("Remove tui-");
            tui.Type(Right + ConPtySession.Enter);
            tui.ExpectText("[no sandboxes]", TimeSpan.FromSeconds(30));

            tui.Type(",");
            tui.ExpectText("Settings > Apps > sbx");
            Assert.DoesNotContain("Uninstall", tui.Text);
            tui.Type(CtrlC);

            Assert.True(tui.WaitForExit(TimeSpan.FromSeconds(10)), "the TUI didn't exit");
            Assert.DoesNotContain("   at ", tui.Text);
        }
        finally
        {
            tui.Dispose();
            Sbx.Run(Suite.Root, "install");   // later tests need it installed
        }
    }
}
