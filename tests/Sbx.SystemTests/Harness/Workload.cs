using System.Text.RegularExpressions;

namespace Sbx.SystemTests;

/// <summary>S73–S75's steps, typed at <c>SBX&gt;</c> in a console: standard git commands, and a full-screen app.</summary>
internal static class Workload
{
    static readonly TimeSpan StepLimit = TimeSpan.FromSeconds(30);

    /// <summary>Types one probe and waits for its verdict; fails with the screen unless OK.</summary>
    static void Step(ConPtySession c, string id, string line)
    {
        c.Line(line);
        var m = c.Expect($@"^PROBE {Regex.Escape(id)} (OK|DENIED)\s*$", StepLimit);
        Assert.True(m.Groups[1].Value == "OK", $"git step {id} failed: {line}\n--- screen:\n{c.Text}");
    }

    /// <summary>
    /// S73: <c>git</c> is the bundle's; init, commit, status, log, a branch with a diff and a commit, back. Runs in
    /// <c>&lt;project&gt;\repo</c>, which must hold <c>a.txt</c>.
    /// </summary>
    public static void Git(ConPtySession c, Shell shell, string install, string project)
    {
        string repo = Path.Combine(project, "repo");
        c.Line("cd repo");
        Step(c, "git-bundle", shell.Outputs("git-bundle", "git --exec-path", install.Replace('\\', '/') + "/git/"));
        Step(c, "git-init", shell.Outputs("git-init", "git init", "Initialized empty Git repository"));
        c.Line("git config user.name sbx");
        c.Line("git config user.email sbx@example.invalid");
        c.Line("git add a.txt");   // prints nothing; the commit below shows it worked
        Step(c, "git-commit", shell.Outputs("git-commit", "git commit -m first", "1 file changed"));
        Step(c, "git-status", shell.Outputs("git-status", "git status", "working tree clean"));
        Step(c, "git-log", shell.Outputs("git-log", "git --no-pager log --oneline", "first"));
        Step(c, "git-branch", shell.Outputs("git-branch", "git switch -c feature", "Switched to a new branch"));
        File.AppendAllText(Path.Combine(repo, "a.txt"), "changed\n");
        Step(c, "git-diff", shell.Outputs("git-diff", "git --no-pager diff", "+changed"));
        Step(c, "git-commit2", shell.Outputs("git-commit2", "git commit -am second", "1 file changed"));
        Step(c, "git-back", shell.Outputs("git-back", "git switch -", "Switched to branch"));
        c.Line("cd ..");
    }

    /// <summary>S74: the test app draws with the console's size, shows typed keys, follows a resize, quits on q.</summary>
    public static void App(ConPtySession c, Shell shell, string probeExe, int cols, int rows)
    {
        c.Line(shell.Start(probeExe));
        var size = c.Expect(@"TUIPROBE (\d+)x(\d+)", StepLimit);
        Assert.True(size.Groups[1].Value == cols.ToString() && size.Groups[2].Value == rows.ToString(),
            $"app drew at {size.Groups[1].Value}x{size.Groups[2].Value}, console is {cols}x{rows}\n--- screen:\n{c.Text}");
        c.Type("abc");
        c.ExpectText("typed: abc", StepLimit);
        c.Resize((short)(cols - 7), (short)(rows - 3));
        c.ExpectText($"TUIPROBE {cols - 7}x{rows - 3}", StepLimit);
        c.Resize((short)cols, (short)rows);
        c.ExpectText($"TUIPROBE {cols}x{rows}", StepLimit);
        c.Type("q");
        c.ExpectText("SBX>", StepLimit);
    }

    /// <summary>A project for the workload: the shell's config, <c>repo\a.txt</c>, the test app.</summary>
    public static string Prepare(SystemSuite suite, string project, string shell)
    {
        SystemSuite.Configure(project, shell);
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(project, "repo")).FullName, "a.txt"), "line one\n");
        string exe = Path.Combine(project, "tuiprobe.exe");
        File.Copy(suite.TuiProbe, exe);
        return exe;
    }
}
