using Sbx.Engine;
using Terminal.Gui.Input;

namespace Sbx.Tests;

/// <summary>T1–T4: launch, welcome, install, Ctrl+C.</summary>
public sealed class WelcomeTests : TuiTest
{
    [Fact]
    public void T01_InstallFromWelcomeGoesToTheMainScreen()
    {
        Engine.Installed = false;
        var tui = Start();
        Assert.Contains("Install", tui.Screen);
        Assert.Contains("Ctrl+C to exit", tui.Screen);

        tui.Press(Key.Enter);

        Assert.Contains("install", Engine.Calls);
        Assert.Contains("Sandboxes", tui.Screen);
        Assert.Contains("[no sandboxes]", tui.Screen);
    }

    [Fact]
    public void T02_InstallWarningsShowInADialogEnterDismisses()
    {
        Engine.Installed = false;
        Engine.InstallWarnings = ["shell pwsh (PowerShell 7+) not found - install PowerShell 7 from the MSI"];
        var tui = Start();
        tui.Press(Key.Enter);
        Assert.Contains("shell pwsh (PowerShell 7+) not found", tui.Screen);

        tui.Press(Key.Enter);

        Assert.DoesNotContain("not found", tui.Screen);
        Assert.Contains("Sandboxes", tui.Screen);
    }

    [Fact]
    public void T03_InstallRefusedStaysOnWelcome()
    {
        Engine.Installed = false;
        Engine.ThrowOn["install"] = new NotSupportedHost("unsupported host: needs Windows 11 24H2");
        var tui = Start();
        tui.Press(Key.Enter);
        Assert.Contains("unsupported host: needs Windows 11 24H2", tui.Screen);

        tui.Press(Key.Esc);

        Assert.Contains("Ctrl+C to exit", tui.Screen);
        Assert.DoesNotContain("Sandboxes", tui.Screen);
    }

    [Fact]
    public void T04_CtrlCQuitsFromAnyScreen()
    {
        Engine.Installed = false;
        var welcome = Start();
        welcome.Press(Key.C.WithCtrl);
        Assert.True(welcome.Tui.Exited);

        var engine = new FakeEngine();
        var main = new TuiHarness(engine, Temp);
        try
        {
            main.Press(Key.C.WithCtrl);
            Assert.True(main.Tui.Exited);
        }
        finally { main.Dispose(); }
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
}
