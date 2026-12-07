using Sbx.Engine;
using Terminal.Gui.Input;

namespace Sbx.Tests;

/// <summary>T16–T19: Del on a sandbox or an orphan, behind the confirm dialog.</summary>
public sealed class RemoveTests : TuiTest
{
    [Fact]
    public void T16_ConfirmOpensOnCancelAndRemoveSelectsTheNextRow()
    {
        string a = Project("alpha"), b = Project("bravo");
        Engine.Listing = [Row(a, minutesAgo: 1), Row(b, minutesAgo: 2)];
        var tui = Start();

        tui.Press(Key.Delete);
        var screen = tui.Screen;
        Assert.Contains("Remove alpha?", screen);
        AssertShows(screen, "Deletes its sandbox profile (240 MB); logins made inside the sandbox go with it. Project files and config are not touched.", ConfirmWidth);
        tui.Press(Key.Enter);   // Cancel is focused
        Assert.DoesNotContain("rm", Engine.Calls);
        Assert.DoesNotContain("Remove alpha?", tui.Screen);

        tui.Press(Key.Delete);
        tui.Press(Key.CursorRight, Key.Enter);   // Remove

        Assert.Contains("rm", Engine.Calls);
        Assert.Equal(a, Engine.Refs.Last().ProjectFolder);
        screen = tui.Screen;
        Assert.DoesNotContain("alpha", screen);
        Assert.Contains("Enter start  s settings  Del remove", screen);   // bravo, the next row, is selected
        tui.Press(Key.Delete);
        Assert.Contains("Remove bravo?", tui.Screen);
    }

    [Fact]
    public void T17_RunningSandboxSaysItEndsItsSessions()
    {
        Engine.Listing = [Row(Project("alpha"), Running(2))];
        var tui = Start();
        tui.Press(Key.Delete);
        AssertShows(tui.Screen, "Ends its 2 running sessions, then deletes its sandbox profile (240 MB).", ConfirmWidth);
    }

    [Fact]
    public void T18_OrphanWordingAndRemoveOrphan()
    {
        Engine.Listing = [Orphan("3f9a1c2e", 5 * 1024 * 1024)];
        var tui = Start();
        tui.Press(Key.Delete);
        var screen = tui.Screen;
        Assert.Contains("Remove orphaned profile 3f9a1c2e?", screen);
        AssertShows(screen, "Deletes the profile folder (5 MB). No sandbox refers to it.", ConfirmWidth);

        tui.Press(Key.CursorRight, Key.Enter);

        Assert.Contains("rm-orphan 3f9a1c2e", Engine.Calls);
        Assert.Contains("[no sandboxes]", tui.Screen);
    }

    [Fact]
    public void T19_ALockedFileShowsTheEnginesMessageAndTheRowStays()
    {
        string a = Project("alpha");
        Engine.Listing = [Row(a)];
        Engine.ThrowOn["rm"] = new ProfileException(@"C:\data\p\abc1234567\locked.db is in use");
        var tui = Start();

        tui.Press(Key.Delete);
        tui.Press(Key.CursorRight, Key.Enter);

        var screen = tui.Screen;
        Assert.Contains(@"C:\data\p\abc1234567\locked.db is in use", screen);
        tui.Press(Key.Enter);
        Assert.Contains("alpha", tui.Screen);
    }

    [Fact]
    public void T19_AnIncompleteRemoveShowsTheCliMessage()
    {
        string a = Project("alpha");
        Engine.Listing = [Row(a)];
        Engine.RemoveResult = new([new RemovedProfile("abc1234567", new SandboxRef(a, null), 10, false, [@"C:\data\p\abc\locked.db"])]);
        var tui = Start();

        tui.Press(Key.Delete);
        tui.Press(Key.CursorRight, Key.Enter);

        Assert.Contains("item(s) could not be deleted (in use?)", tui.Screen);
    }
}
