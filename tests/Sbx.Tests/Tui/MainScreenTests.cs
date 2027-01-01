using Sbx.Engine;
using Terminal.Gui.Input;

namespace Sbx.Tests;

/// <summary>T5–T15: rows, naming, refresh, hints, start and hand-over, stop, navigation.</summary>
public sealed class MainScreenTests : TuiTest
{
    [Fact]
    public void T05_RowsMostRecentFirstThenOrphansWithTheirStates()
    {
        string a = Project("alpha"), b = Project("bravo"), c = Project("charlie");
        Engine.Listing = [Row(a, minutesAgo: 30), Orphan("3f9a1c2e"), Row(b, Running(2), minutesAgo: 1), Row(c, new SandboxState.FolderMissing(), minutesAgo: 10)];
        var screen = Start().Screen;

        var lines = screen.Split('\n');
        int Line(string text) => Array.FindIndex(lines, l => l.Contains(text));
        Assert.True(Line("bravo") < Line("charlie") && Line("charlie") < Line("alpha") && Line("alpha") < Line("orphaned profile 3f9a1c2e"), screen);
        Assert.Contains("running (2 sessions)", LineWith(screen, "bravo"));
        Assert.Contains("stopped", LineWith(screen, "alpha"));
        Assert.Contains("folder missing", LineWith(screen, "charlie"));
        Assert.Contains("orphan", LineWith(screen, "orphaned profile 3f9a1c2e"));
        Assert.Contains("+ New sandbox", screen);
    }

    [Fact]
    public void T05_NoSandboxes()
    {
        var screen = Start().Screen;
        Assert.Contains("[no sandboxes]", screen);
        Assert.Contains("+ New sandbox", screen);
    }

    [Fact]
    public void T05_MoreRowsThanFitScrollWithTheSelection()
    {
        Engine.Listing = [.. Enumerable.Range(1, 20).Select(i => Row(Project($"p{i:D2}"), minutesAgo: i))];
        var tui = Start();
        Assert.Contains("p01", tui.Screen);
        Assert.DoesNotContain("p20", tui.Screen);

        for (int i = 0; i < 19; i++) tui.Press(Key.CursorDown);

        var screen = tui.Screen;
        Assert.Contains("p20", screen);
        Assert.DoesNotContain("p01", screen);
        Assert.Contains("Sandboxes", screen);   // the heading stays
    }

    [Fact]
    public void T06_SharedNamesShowPathsSharedFoldersAddConfigNames()
    {
        string one = Directory.CreateDirectory(Path.Combine(Temp, "one", "app")).FullName;
        string two = Directory.CreateDirectory(Path.Combine(Temp, "two", "app")).FullName;
        string solo = Project("solo");
        Engine.Listing = [Row(one), Row(two), Row(two, config: Path.Combine(two, "ci.json")), Row(solo), Row(solo, config: Path.Combine(solo, "ci.json"))];
        var screen = Start().Screen;

        Assert.Contains(@"\one\app", screen);   // long paths are elided from the left
        Assert.Contains(@"\two\app (config.json)", screen);
        Assert.Contains(@"\two\app (ci.json)", screen);
        Assert.Contains("solo (config.json)", screen);   // a unique folder name stays short
        Assert.Contains("solo (ci.json)", screen);
        Assert.DoesNotContain(@"\solo (", screen);
        Assert.Equal(@"…\one\app", MainScreen.Fit(one, 9));
    }

    [Fact]
    public void T07_RefreshShowsChangesWithinOneTickAndKeepsTheSelection()
    {
        string a = Project("alpha"), b = Project("bravo");
        Engine.Listing = [Row(a, minutesAgo: 1), Row(b, minutesAgo: 2)];
        var tui = Start();
        tui.Press(Key.CursorDown);   // bravo selected
        Assert.Contains("Enter start  s settings  Del remove", tui.Screen);

        string c = Project("charlie");
        Engine.Listing = [Row(a, minutesAgo: 1), Row(b, Running(1), minutesAgo: 2), Row(c, minutesAgo: 3)];
        tui.Tick();

        var screen = tui.Screen;
        Assert.Contains("charlie", screen);
        Assert.Contains("running (1 session)", LineWith(screen, "bravo"));
        Assert.Contains("x stop", screen);   // hints follow bravo, still selected and now running
    }

    [Fact]
    public void T08_HintsFollowTheSelection()
    {
        string a = Project("alpha");
        Engine.Listing = [Row(a, Running(1), minutesAgo: 1), Row(Project("bravo"), minutesAgo: 2), Orphan("3f9a1c2e")];
        var tui = Start();
        Assert.Contains("Enter start  x stop  s settings  Del remove  Ctrl+C to quit", tui.Screen);
        tui.Press(Key.CursorDown);
        Assert.Contains("Enter start  s settings  Del remove  Ctrl+C to quit", tui.Screen);
        Assert.DoesNotContain("x stop", tui.Screen);
        tui.Press(Key.CursorDown);
        Assert.Contains("Del remove  Ctrl+C to quit", tui.Screen);
        Assert.DoesNotContain("Enter start", tui.Screen);
        tui.Press(Key.CursorDown);
        Assert.Contains("Enter new sandbox  Ctrl+C to quit", tui.Screen);
    }

    [Fact]
    public void T08_AnEmptyListStillShowsTheQuitHint()
    {
        Engine.Listing = [];
        var tui = Start();
        Assert.Contains(", sbx settings  Ctrl+C to quit", tui.Screen);
    }

    [Fact]
    public void T09_EnterStartsHandsOverAndComesBackWithTheExitCode()
    {
        Engine.Listing = [Row(Project("alpha"))];
        Engine.ExitCode = 3;
        var tui = Start();

        tui.Press(Key.Enter);

        Assert.Equal(["list", "prepare", "run"], Engine.Calls.Where(c => c is "prepare" or "run" or "list").Distinct());
        Assert.Equal(["release", "session exit 3", "retake"], tui.Host.Events);
        Assert.Contains("Session ended (exit 3)", tui.Screen);
        Assert.Contains("Sandboxes", tui.Screen);
    }

    [Fact]
    public void T09_StartWarningsGoToTheConsoleBeforeTheSession()
    {
        string a = Project("alpha");
        Engine.Listing = [Row(a)];
        Engine.Plan = FakeEngine.NewPlan(new SandboxRef(a, null), false, "mount 'x': target 'C:\\elsewhere' ignored");
        var tui = Start();
        var error = new StringWriter();
        var was = Console.Error;
        Console.SetError(error);
        try { tui.Press(Key.Enter); }
        finally { Console.SetError(was); }

        Assert.Contains("warning: mount 'x': target 'C:\\elsewhere' ignored", error.ToString());
    }

    [Fact]
    public void T10_ARefusalShowsADialogAndNoSession()
    {
        Engine.Listing = [Row(Project("alpha"))];
        Engine.ThrowOn["prepare"] = new StartRefused("mount 'C:\\gone': source does not exist: C:\\gone");
        var tui = Start();

        tui.Press(Key.Enter);
        Assert.Contains("mount 'C:\\gone': source does not exist: C:\\gone", tui.Screen);
        tui.Press(Key.Esc);

        Assert.DoesNotContain("source does not exist", tui.Screen);
        Assert.DoesNotContain("run", Engine.Calls);
        Assert.Empty(tui.Host.Events);
    }

    [Fact]
    public void T11_ARunningSandboxShowsTheNoticeForOneSecondThenHandsOver()
    {
        Engine.Listing = [Row(Project("alpha"), Running(1))];
        Engine.AnotherSessionRunning = true;
        var tui = Start();

        tui.Press(Key.Enter);
        Assert.Contains("sandbox already running. starting another session..", tui.Screen);
        Assert.Empty(tui.Host.Events);

        tui.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal("release", tui.Host.Events[0]);
        Assert.Contains("run", Engine.Calls);
    }

    [Fact]
    public void T12_SessionFailedShowsTheMessageAndTheLog()
    {
        string log = Path.Combine(Temp, "session-x.log");
        File.WriteAllLines(log, Enumerable.Range(1, 300).Select(i => $"log line {i:D3}"));
        Engine.Listing = [Row(Project("alpha"))];
        Engine.Session = () => throw new SessionFailed($"the session failed to start; see {log}", log);
        var tui = Start();

        tui.Press(Key.Enter);
        Assert.Contains("the session failed to start", tui.Screen);
        Assert.Contains("View log", tui.Screen);

        tui.Press(Key.Enter);   // View log (focused)
        var screen = tui.Screen;
        Assert.Contains("log line 300", screen);
        Assert.DoesNotContain("log line 100", screen);
        for (int i = 0; i < 199; i++) tui.Press(Key.CursorUp);
        screen = tui.Screen;
        Assert.Contains("log line 101", screen);   // the first of the last 200
        Assert.DoesNotContain("log line 100", screen);
    }

    [Fact]
    public void T13_KeysTypedBeforeTheHandOverDoNothing()
    {
        Engine.Listing = [Row(Project("alpha"), Running(1))];
        Engine.AnotherSessionRunning = true;
        var tui = Start();

        tui.Press(Key.Enter);
        tui.Press(Key.X, Key.Delete, Key.S, new Key(','), Key.Enter);
        tui.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(1, Engine.Calls.Count(c => c == "prepare"));
        Assert.Equal(1, Engine.Calls.Count(c => c == "run"));
        Assert.DoesNotContain("stop", Engine.Calls);
        Assert.DoesNotContain("rm", Engine.Calls);
        Assert.Contains("Sandboxes", tui.Screen);
    }

    [Fact]
    public void T14_XStopsARunningSandbox()
    {
        string a = Project("alpha");
        Engine.Listing = [Row(a, Running(2))];
        var tui = Start();
        tui.Press(Key.X);
        Assert.Contains("stop", Engine.Calls);
        Assert.Equal(a, Engine.Refs.Last().ProjectFolder);
    }

    [Fact]
    public void T15_NavigationToSettingsNewSandboxAndSbxSettings()
    {
        Engine.Listing = [Row(Project("alpha"))];
        var tui = Start();

        tui.Press(Key.S);
        Assert.Contains("Sandbox settings — alpha", tui.Screen);
        tui.Press(Key.Esc);
        Assert.Contains("Sandboxes", tui.Screen);

        tui.Press(Key.CursorDown, Key.Enter);   // + New sandbox
        Assert.Contains("New sandbox — Project folder", tui.Screen);
        tui.Press(Key.Esc);
        Assert.Contains("Sandboxes", tui.Screen);

        tui.Press(new Key(','));
        Assert.Contains("Remove all sandboxes", tui.Screen);
        tui.Press(Key.Esc);
        Assert.Contains("Sandboxes", tui.Screen);
    }
}
