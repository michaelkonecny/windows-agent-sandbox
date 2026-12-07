using Sbx.Engine;
using Terminal.Gui.Input;

namespace Sbx.Tests;

/// <summary>T20–T27: the New sandbox steps.</summary>
public sealed class NewSandboxTests : TuiTest
{
    /// <summary>Main screen → + New sandbox (the last row).</summary>
    internal TuiHarness OpenNewSandbox(string cwd)
    {
        var tui = Start(cwd);
        for (int i = 0; i < Engine.Listing.Count; i++) tui.Press(Key.CursorDown);
        tui.Press(Key.Enter);
        Assert.Contains("New sandbox — Project folder", tui.Screen);
        return tui;
    }

    [Fact]
    public void T20_StepOneIsPrefilledAndRefusesAMissingFolder()
    {
        string here = Project("here");
        var tui = OpenNewSandbox(here);
        Assert.True(tui.Screen.Contains(here), tui.Screen);

        tui.Type(Path.Combine(Temp, "nope"));
        tui.Press(Key.Enter);

        Assert.Contains("! Folder not found", tui.Screen);
        Assert.Contains("1/3", tui.Screen);
    }

    [Fact]
    public void T21_NoConfigInitializeCallsInitThenReadyAndEscKeepsTheFile()
    {
        string bare = Project("bare", config: null);
        var tui = OpenNewSandbox(bare);
        tui.Press(Key.Enter);
        AssertShows(tui.Screen, $"No .sandbox/config.json in {bare}", 75);

        tui.Press(Key.Enter);   // Initialize a new config

        Assert.Contains($"init {bare}", Engine.Calls);
        Assert.Contains("New sandbox — Ready", tui.Screen);
        tui.Press(Key.Esc);
        Assert.True(File.Exists(Path.Combine(bare, ".sandbox", "config.json")));
        Assert.DoesNotContain(Engine.Calls, c => c.StartsWith("rm"));
    }

    [Fact]
    public void T22_ExistingConfigUseThisOneOrChooseAnother()
    {
        string app = Project("app");
        var tui = OpenNewSandbox(app);
        tui.Press(Key.Enter);
        AssertShows(tui.Screen, $"Found {Path.Combine(app, ".sandbox", "config.json")}", 75);

        tui.Press(Key.Enter);   // Use this one
        Assert.Contains("New sandbox — Ready", tui.Screen);

        tui.Press(Key.Esc);
        tui.Press(Key.CursorDown, Key.Enter);   // Choose a different path
        Assert.Contains("Config  ", tui.Screen);
        Assert.Contains("2/3", tui.Screen);
    }

    [Fact]
    public void T23_AnotherPathThatDoesNotExist()
    {
        string bare = Project("bare", config: null);
        var tui = OpenNewSandbox(bare);
        tui.Press(Key.Enter);
        tui.Press(Key.CursorDown, Key.Enter);   // Use a config from another path

        tui.Type(Path.Combine(Temp, "missing.json"));
        tui.Press(Key.Enter);

        Assert.Contains("! Config not found", tui.Screen);
    }

    [Fact]
    public void T24_AlreadyInTheListThenEnterSelectsIt()
    {
        string app = Project("app"), other = Project("other");
        Engine.Listing = [Row(other, minutesAgo: 1), Row(app, minutesAgo: 2)];
        var tui = OpenNewSandbox(app);
        tui.Press(Key.Enter);   // folder
        tui.Press(Key.Enter);   // Use this one

        Assert.Contains("! Already in the list", tui.Screen);
        tui.Press(Key.Enter);

        Assert.Contains("Sandboxes", tui.Screen);
        tui.Press(Key.Delete);
        Assert.Contains("Remove app?", tui.Screen);   // app is the selected row
    }

    [Fact]
    public void T25_ReadySummaryAndAnInvalidConfig()
    {
        string app = Project("app", """{ "mounts": [ { "source": ".", "mode": "rw" } ], "shell": "pwsh", "network": "claude-api-only", "environment": { "A": "1", "B": { "env": "B" } } }""");
        var tui = OpenNewSandbox(app);
        tui.Press(Key.Enter, Key.Enter);
        Assert.Contains("pwsh — PowerShell 7+ · claude-api-only · 1 mount · 2 env vars", tui.Screen);

        string broken = Project("broken", "{ not json");
        var second = OpenNewSandbox(broken);
        second.Press(Key.Enter, Key.Enter);
        var screen = second.Screen;
        Assert.Contains("! Config invalid:", screen);
        Assert.Contains("Start", screen);
    }

    [Fact]
    public void T26_StartRunsTheSessionAndTheSandboxJoinsTheList()
    {
        string app = Project("app");
        var tui = OpenNewSandbox(app);
        tui.Press(Key.Enter, Key.Enter);
        Engine.ExitCode = 0;
        Engine.Session = () =>
        {
            Engine.Listing = [Row(app)];   // the engine records it on start
            return 0;
        };

        tui.Press(Key.Enter);   // Start

        Assert.Equal(app, Engine.Refs.Last().ProjectFolder);
        Assert.Equal(["release", "session exit 0", "retake"], tui.Host.Events);
        var screen = tui.Screen;
        Assert.Contains("Session ended (exit 0)", screen);
        Assert.Contains("app", LineWith(screen, "stopped"));
    }

    [Fact]
    public void T27_EditSettingsAndBack()
    {
        string app = Project("app");
        var tui = OpenNewSandbox(app);
        tui.Press(Key.Enter, Key.Enter);

        tui.Press(Key.CursorDown, Key.Enter);   // Edit settings
        Assert.Contains("Sandbox settings — app", tui.Screen);
        tui.Press(Key.Esc);

        Assert.Contains("New sandbox — Ready", tui.Screen);
    }
}
