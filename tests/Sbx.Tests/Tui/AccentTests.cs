using Sbx.Engine;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;

namespace Sbx.Tests;

/// <summary>T51–T58: the accent color (TUI spec, Accent color) — read from the drawn cells.</summary>
public sealed class AccentTests : TuiTest
{
    static readonly Color Accent = new(0xCA, 0x00, 0xB0);
    static readonly Color White = new(0xFF, 0xFF, 0xFF);

    static void AssertAccentText(Terminal.Gui.Drawing.Attribute cell) =>
        Assert.True(cell.Foreground == Accent, $"foreground {cell.Foreground}, want the accent");

    static void AssertFocus(Terminal.Gui.Drawing.Attribute cell) =>
        Assert.True(cell.Foreground == White && cell.Background == Accent, $"{cell}, want white on the accent");

    static void AssertNoAccent(Terminal.Gui.Drawing.Attribute cell) =>
        Assert.True(cell.Foreground != Accent && cell.Background != Accent, $"{cell}, want no accent");

    TuiHarness MainWithTwo()
    {
        Engine.Listing = [Row(Project("alpha"), minutesAgo: 1), Row(Project("bravo"), minutesAgo: 2)];
        return Start();
    }

    [Fact]
    public void T51_LogoInTheAccent()
    {
        var tui = MainWithTwo();
        AssertAccentText(tui.CellOf("▗█▀▀"));
        AssertAccentText(tui.CellOf("▝▀▀▀"));
    }

    [Fact]
    public void T52_ScreenBorderAndDialogBorderInTheAccent()
    {
        var tui = MainWithTwo();
        AssertAccentText(tui.CellOf("┌"));

        tui.Press(Key.Delete);   // confirm dialog for alpha
        var (col, row) = tui.Find("Remove alpha?");
        Assert.Equal("│", tui.Screen.Split('\n')[row][col - 2].ToString());
        AssertAccentText(tui.CellAt(col - 2, row));
    }

    [Fact]
    public void T53_FocusedMainRowIsWhiteOnTheAccentOthersAreNot()
    {
        var tui = MainWithTwo();
        AssertFocus(tui.CellOf("alpha"));
        AssertNoAccent(tui.CellOf("bravo"));

        tui.Press(Key.CursorDown);
        AssertFocus(tui.CellOf("bravo"));
        AssertNoAccent(tui.CellOf("alpha"));
    }

    [Fact]
    public void T54_FocusedDialogButtonIsWhiteOnTheAccent()
    {
        var tui = MainWithTwo();
        tui.Press(Key.Delete);
        AssertFocus(tui.CellOf("Cancel"));
        AssertNoAccent(tui.CellOf("Remove", tui.Find("Cancel").Row));
    }

    [Fact]
    public void T55_FocusedSettingsRowIsWhiteOnTheAccent()
    {
        Engine.Listing = [Row(Project("app"))];
        var tui = Start();
        tui.Press(Key.S);
        AssertFocus(tui.CellOf("< git-bash"));
    }

    [Fact]
    public void T56_HintKeysBoldInTheAccentTheWordsAfterThemNot()
    {
        var tui = MainWithTwo();
        var (col, row) = tui.Find("Enter start");
        var key = tui.CellAt(col, row);
        AssertAccentText(key);
        Assert.True(key.Style.HasFlag(TextStyle.Bold), $"{key}, want bold");
        AssertNoAccent(tui.CellAt(col + "Enter ".Length, row));   // "start"
        AssertAccentText(tui.CellOf("Del remove"));
        AssertNoAccent(tui.CellAt(tui.Find("Del remove").Col + "Del ".Length, row));
        AssertAccentText(tui.CellOf(", sbx settings"));
    }

    [Fact]
    public void T58_MessageDialogHintIsEnterToDismiss()
    {
        Engine.Listing = [Row(Project("alpha"))];
        Engine.ThrowOn["prepare"] = new StartRefused("refused");
        var tui = Start();
        tui.Press(Key.Enter);

        var (col, row) = tui.Find("Enter to dismiss");
        Assert.DoesNotContain("Esc", tui.Screen.Split('\n')[row]);
        AssertAccentText(tui.CellAt(col, row));
        AssertNoAccent(tui.CellAt(col + "Enter ".Length, row));   // "to dismiss"
    }

    [Fact]
    public void T57_NoAccentOnAFocusedTextFieldOrAnErrorLine()
    {
        var tui = Start();   // no sandboxes: "+ New sandbox" focused
        tui.Press(Key.Enter);
        Assert.Contains("New sandbox — Project folder", tui.Screen);
        AssertNoAccent(tui.CellOf(Temp[..3], tui.Find("Folder").Row));   // the focused field's text

        tui.Type("nope-missing");
        tui.Press(Key.Enter);
        AssertNoAccent(tui.CellOf("! Folder not found"));
    }
}
