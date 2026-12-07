namespace Sbx.SystemTests;

/// <summary>S64: the installed TUI in an 80×24 ConPTY, driven by keystrokes from install to uninstall.</summary>
public sealed class TuiTests(SystemSuite suite) : SystemTest(suite)
{
    const string Right = "\x1b[C", Down = "\x1b[B", Delete = "\x1b[3~";

    [Fact]
    public void S64_InstallNewSandboxStartRemoveUninstall()
    {
        Suite.Require();
        Sbx.Run(Suite.Root, "uninstall").ExpectCode(0);
        string project = NewProject("tui");
        var shell = new Shell("git-bash");
        var tui = new ConPtySession(project, 80, 24, $"\"{Sbx.Exe}\"");
        try
        {
            tui.ExpectText("Ctrl+C to exit");
            tui.Type(ConPtySession.Enter);   // Install
            tui.ExpectText("Sandboxes", TimeSpan.FromSeconds(60));
            Thread.Sleep(1000);
            if (tui.Text.Contains("Installed, with warnings"))   // e.g. pwsh missing; drawn over the main screen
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
            tui.ExpectText("Remove all sandboxes");
            tui.Type(Down + ConPtySession.Enter);
            tui.ExpectText("Uninstall sbx?");
            tui.Type(Right + ConPtySession.Enter);
            tui.ExpectText("sbx uninstalled. Delete the install folder", TimeSpan.FromSeconds(60));
            tui.Type(ConPtySession.Enter);

            Assert.True(tui.WaitForExit(TimeSpan.FromSeconds(10)), "the TUI didn't exit");
            Assert.DoesNotContain("   at ", tui.Text);
            Assert.False(Directory.Exists(SystemSuite.DataFolder));
        }
        finally
        {
            tui.Dispose();
            Sbx.Run(Suite.Root, "install");   // later tests need it installed
        }
    }
}
