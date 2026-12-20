using Sbx.Engine;
using Terminal.Gui.Input;

namespace Sbx.Tests;

/// <summary>T38, T45, T47–T49: sbx settings.</summary>
public sealed class SbxSettingsTests : TuiTest
{
    const string Hint = "runs in every session; replaces a config's command";

    DataFolder Data => Engine.SettingsData;

    /// <summary>Main screen → <c>,</c>; <paramref name="settings"/>: the settings file's content, none when null.</summary>
    TuiHarness Open(string? settings = null)
    {
        Engine.SettingsData = new DataFolder(Path.Combine(Temp, "data"));
        if (settings is not null)
        {
            Directory.CreateDirectory(Data.Root);
            File.WriteAllText(Data.Settings, settings);
        }
        var tui = Start();
        tui.Press(new Key(','));
        Assert.Contains("Settings", tui.Screen);
        return tui;
    }

    [Fact]
    public void T38_RemoveAllConfirmsWithCountsThenGoesToTheMainScreen()
    {
        Engine.Listing = [Row(Project("alpha")), Row(Project("bravo")), Orphan("3f9a1c2e")];
        var tui = Open();
        tui.Press(Key.Tab, Key.Enter);   // past the Launch command field to Remove all sandboxes

        var screen = tui.Screen;
        Assert.Contains("Remove all sandboxes?", screen);
        AssertShows(screen, "Ends every session, then deletes all 3 sandbox profiles (orphans included). Project files and configs are not touched.", ConfirmWidth);
        tui.Press(Key.CursorRight, Key.Enter);

        Assert.Contains("rm-all", Engine.Calls);
        Assert.Contains("[no sandboxes]", tui.Screen);
    }

    [Fact]
    public void T45_SbxSettingsPointsToSettingsAppsAndHasNoUninstall()
    {
        var tui = Open();
        Assert.Contains("Remove all sandboxes", tui.Screen);
        Assert.Contains("To uninstall sbx:", tui.Screen);
        Assert.Contains("Settings > Apps > sbx", tui.Screen);
        Assert.DoesNotContain("[ Uninstall ]", tui.Screen);

        tui.Press(Key.Tab, Key.CursorDown, Key.Enter);   // nothing below Remove all: ↓ cycles back to the field, where Enter does nothing

        Assert.DoesNotContain("uninstall", Engine.Calls);
        Assert.DoesNotContain("Remove all sandboxes?", tui.Screen);
        Assert.False(tui.Tui.Exited);
    }

    [Fact]
    public void T47_LaunchCommandFieldShowsTheSettingAndHintAndIsFocused()
    {
        var tui = Open("""{ "command": "claude" }""");
        Assert.Contains("Launch command  claude", tui.Screen);
        Assert.Contains(Hint, tui.Screen);

        tui.Press(Key.End);
        tui.Type(" --resume");

        Assert.Contains("Launch command  claude --resume", tui.Screen);
        Assert.Contains("Settings [modified]", tui.Screen);
    }

    [Fact]
    public void T47_CtrlSSavesTheCommandAndClearsTheMarker()
    {
        var tui = Open("""{ "keep": 1 }""");
        Assert.Matches(@"Launch command\s+│", LineWith(tui.Screen, "Launch command")!);   // empty without a command
        tui.Type("claude");

        tui.Press(Key.S.WithCtrl);

        Assert.Contains("save-settings", Engine.Calls);
        Assert.DoesNotContain("[modified]", tui.Screen);
        Assert.Equal("claude", UserSettings.Load(Data).Command);
        Assert.Contains("\"keep\": 1", File.ReadAllText(Data.Settings));
    }

    [Fact]
    public void T47_EmptiedAndSavedTheCommandIsRemoved()
    {
        var tui = Open("""{ "command": "claude" }""");
        tui.Press(Key.End);
        for (int i = 0; i < "claude".Length; i++) tui.Press(Key.Backspace);

        tui.Press(Key.S.WithCtrl);

        Assert.DoesNotContain("\"command\"", File.ReadAllText(Data.Settings));
    }

    [Fact]
    public void T48_EscWithUnsavedChangesAsks()
    {
        var tui = Open();
        tui.Type("claude");

        tui.Press(Key.Esc);
        Assert.Contains("Unsaved changes", tui.Screen);
        AssertShows(tui.Screen, $"Save changes to {Data.Settings}?", ConfirmWidth);
        tui.Press(Key.Enter);   // Cancel
        Assert.Contains("Settings [modified]", tui.Screen);

        tui.Press(Key.Esc, Key.CursorRight, Key.Enter);   // Discard
        Assert.Contains("Sandboxes", tui.Screen);
        Assert.False(File.Exists(Data.Settings));

        tui.Press(new Key(','));
        tui.Type("claude");
        tui.Press(Key.Esc, Key.CursorRight, Key.CursorRight, Key.Enter);   // Save
        Assert.Contains("Sandboxes", tui.Screen);
        Assert.Equal("claude", UserSettings.Load(Data).Command);
    }

    [Fact]
    public void T48_CtrlCWithUnsavedChangesAsksFirst()
    {
        var tui = Open();
        tui.Type("claude");

        tui.Press(Key.C.WithCtrl);

        Assert.False(tui.Tui.Exited);
        Assert.Contains("Unsaved changes", tui.Screen);
    }

    [Fact]
    public void T49_InvalidSettingsReplaceTheFieldAndRemoveAllStillWorks()
    {
        Engine.ThrowOn["open-settings"] = new ConfigException("settings file C:\\data\\settings.json: invalid JSON at line 1, column 3");
        Engine.Listing = [Row(Project("alpha"))];
        var tui = Open();

        AssertOn(tui.Screen, "! Settings invalid: settings file C:\\data\\settings.json:");
        AssertOn(tui.Screen, "line 1, column 3");   // wrapped at the screen's width
        Assert.DoesNotContain("Launch command", tui.Screen);
        Assert.DoesNotContain(Hint, tui.Screen);

        tui.Press(Key.Enter);   // Remove all sandboxes, focused
        Assert.Contains("Remove all sandboxes?", tui.Screen);
    }
}
