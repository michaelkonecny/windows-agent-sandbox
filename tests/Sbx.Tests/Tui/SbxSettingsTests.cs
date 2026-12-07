using Terminal.Gui.Input;

namespace Sbx.Tests;

/// <summary>T38–T39: sbx settings.</summary>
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
    public void T39_UninstallConfirmsNamesTheInstallFolderAndEnterExits()
    {
        var tui = Start();
        tui.Press(new Key(','));
        tui.Press(Key.CursorDown, Key.Enter);   // Uninstall
        Assert.Contains("Uninstall sbx?", tui.Screen);

        tui.Press(Key.CursorRight, Key.Enter);

        Assert.Contains("uninstall", Engine.Calls);
        Assert.Contains(@"sbx uninstalled. Delete the install folder: C:\tools\sbx", tui.Screen);
        Assert.False(tui.Tui.Exited);
        tui.Press(Key.Enter);
        Assert.True(tui.Tui.Exited);
    }
}
