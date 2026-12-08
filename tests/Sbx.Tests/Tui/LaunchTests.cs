using Sbx.Engine;
using Terminal.Gui.Input;

namespace Sbx.Tests;

/// <summary>T41–T44, T4: launch with the install step pending, the update notice, Ctrl+C.</summary>
public sealed class LaunchTests : TuiTest
{
    [Fact]
    public void T41_APendingInstallStepRunsAtLaunchThenTheMainScreen()
    {
        Engine.Installed = false;
        var tui = Start();

        Assert.Contains("install", Engine.Calls);
        Assert.Contains("Sandboxes", tui.Screen);
        Assert.Contains("[no sandboxes]", tui.Screen);
        Assert.DoesNotContain("[ Install ]", tui.Screen);
    }

    [Fact]
    public void T41_NothingPendingRunsNoInstallStep()
    {
        var tui = Start();
        Assert.DoesNotContain("install", Engine.Calls);
        Assert.Contains("Sandboxes", tui.Screen);
    }

    [Fact]
    public void T42_InstallStepWarningsShowInADialogEnterDismisses()
    {
        Engine.Installed = false;
        Engine.InstallWarnings = ["shell pwsh (PowerShell 7+) not found - install PowerShell 7 from the MSI"];
        var tui = Start();
        Assert.Contains("shell pwsh (PowerShell 7+) not found", tui.Screen);

        tui.Press(Key.Enter);

        Assert.DoesNotContain("not found", tui.Screen);
        Assert.Contains("Sandboxes", tui.Screen);
    }

    [Fact]
    public void T43_InstallStepRefusedShowsTheRefusalThenTheMainScreen()
    {
        Engine.Installed = false;
        Engine.ThrowOn["install"] = new NotSupportedHost("unsupported host: needs Windows 11 24H2");
        var tui = Start();
        Assert.Contains("unsupported host: needs Windows 11 24H2", tui.Screen);

        tui.Press(Key.Enter);

        Assert.DoesNotContain("unsupported host", tui.Screen);
        Assert.Contains("Sandboxes", tui.Screen);
    }

    [Fact]
    public void T04_CtrlCQuits()
    {
        var tui = Start();
        tui.Press(Key.C.WithCtrl);
        Assert.True(tui.Tui.Exited);
    }

    [Fact]
    public void T04_CtrlCWithUnsavedSettingsAsksFirst()
    {
        string app = Project("app");
        Engine.Listing = [Row(app)];
        var tui = Start();
        tui.Press(Key.S);   // settings of the selected sandbox
        tui.Press(Key.CursorRight);   // shell → next kind: a change
        Assert.Contains("Config [modified]", tui.Screen);

        tui.Press(Key.C.WithCtrl);

        Assert.False(tui.Tui.Exited);
        Assert.Contains("Unsaved changes", tui.Screen);
        tui.Press(Key.CursorRight, Key.Enter);   // Discard
        Assert.True(tui.Tui.Exited);
    }

    [Fact]
    public void T44_TheUpdateNoticeShowsInTheFooter()
    {
        Engine.UpdateNotice = "sbx 0.1.4 is available (you have 0.1.3) - run 'sbx update'";
        Assert.Contains("sbx 0.1.4 is available (you have 0.1.3) - run 'sbx update'", Start().Screen);
    }

    [Fact]
    public void T44_NoNoticeNoFooterLine()
    {
        Assert.DoesNotContain("is available", Start().Screen);
    }
}
