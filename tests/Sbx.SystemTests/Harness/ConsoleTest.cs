namespace Sbx.SystemTests;

/// <summary>Base of tests that type into host consoles (cmd in a ConPTY); disposes every console it opened.</summary>
public abstract class ConsoleTest(SystemSuite suite) : SystemTest(suite)
{
    readonly List<ConPtySession> consoles = [];

    /// <summary>A host console in <paramref name="cwd"/> at <c>HOST&gt;</c>, with the installed sbx on PATH.</summary>
    protected ConPtySession Console(string cwd)
    {
        var c = new ConPtySession(cwd);
        consoles.Add(c);
        c.ExpectText(ConPtySession.HostPrompt);
        c.Line($"set \"PATH={Suite.Install};%PATH%\"");
        c.ExpectText(ConPtySession.HostPrompt);
        return c;
    }

    /// <summary>Types <paramref name="start"/> and sets the sandbox prompt; returns at <c>SBX&gt;</c>.</summary>
    protected static void Enter(ConPtySession c, Shell shell, string start = "sbx start")
    {
        c.Line(start);
        Thread.Sleep(shell.IsPowerShell ? 3000 : 1500);   // let the shell take the console before typing at it
        c.Line(shell.SetPrompt());
        c.ExpectText("SBX>", SbxCli.SessionLimit);
    }

    protected static void Exit(ConPtySession c)
    {
        c.Line("exit 0");
        c.ExpectText(ConPtySession.HostPrompt, SbxCli.SessionLimit);
    }

    /// <summary>Types <c>echo abx</c>, Backspace, <c>c</c>, Enter; expects <c>abc</c> printed.</summary>
    protected static void EditLine(ConPtySession c)
    {
        c.Type("echo abx");
        c.ExpectText("echo abx");
        c.Type(ConPtySession.Backspace + "c" + ConPtySession.Enter);
        c.Expect(@"^abc\s*$");
    }

    public override void Dispose()
    {
        foreach (var c in consoles) c.Dispose();
        base.Dispose();
    }
}
