using Sbx.Engine;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sbx;

/// <summary>Welcome (not installed): Install → warnings, if any → main screen; a refusal stays here.</summary>
internal sealed class WelcomeScreen(Tui tui) : TuiScreen(tui)
{
    Button? install;

    protected override void Fill(View content)
    {
        content.Add(Ui.Label(Ui.Logo, 1, 0));
        content.Add(install = Ui.Button("Install", 2, Ui.LogoHeight + 1, Install));
        content.Add(Ui.Label("Ctrl+C to exit", 1, Ui.LogoHeight + 3));
    }

    public override void Focus() => install?.SetFocus();

    void Install() => Tui.Work("Installing…", Tui.Engine.Install,
        warnings =>
        {
            Tui.Show(new MainScreen(Tui));
            if (warnings.Count > 0) Tui.ShowOverlay(new MessageDialog(Tui, "Installed, with warnings", string.Join("\n", warnings)));
        },
        e => Tui.ShowOverlay(new MessageDialog(Tui, "Can't install", e is SbxException ? e.Message : $"unexpected failure ({e.GetType().Name})")));
}
