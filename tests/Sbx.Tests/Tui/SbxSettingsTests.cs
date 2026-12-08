using Terminal.Gui.Input;

namespace Sbx.Tests;

/// <summary>T38, T45: sbx settings.</summary>
public sealed class SbxSettingsTests : TuiTest
{
    [Fact]
    public void T38_RemoveAllConfirmsWithCountsThenGoesToTheMainScreen()
    {
        Engine.Listing = [Row(Project("alpha")), Row(Project("bravo")), Orphan("3f9a1c2e")];
        var tui = Start();
        tui.Press(new Key(','));
        tui.Press(Key.Enter);   // Remove all sandboxes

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
        var tui = Start();
        tui.Press(new Key(','));
        Assert.Contains("Remove all sandboxes", tui.Screen);
        Assert.Contains("To uninstall sbx:", tui.Screen);
        Assert.Contains("Settings > Apps > sbx", tui.Screen);
        Assert.DoesNotContain("[ Uninstall ]", tui.Screen);

        tui.Press(Key.CursorDown, Key.Enter);   // nothing below Remove all to press

        Assert.DoesNotContain("uninstall", Engine.Calls);
        Assert.False(tui.Tui.Exited);
    }
}
