using Sbx.Engine;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sbx;

/// <summary>sbx settings: Remove all sandboxes behind a confirm; where to uninstall sbx (Settings → Apps — distribution spec, Uninstall).</summary>
internal sealed class SbxSettingsScreen(Tui tui) : TuiScreen(tui)
{
    Button? first;

    protected override void Fill(View content)
    {
        content.Add(Ui.Label("Settings", 1, 0));
        content.Add(first = Ui.Button("Remove all sandboxes", 2, 2, ConfirmRemoveAll));
        content.Add(Ui.Label("To uninstall sbx:", 1, 4));
        content.Add(Ui.Label("Settings > Apps > sbx", 1, 5));
        content.Add(Ui.Label("Esc to go back", 1, 7));
    }

    public override void Focus() => first?.SetFocus();

    public override bool OnKey(Key key)
    {
        if (key != Key.Esc) return false;
        Tui.Show(new MainScreen(Tui));
        return true;
    }

    static string Failure(Exception e) => e is SbxException ? e.Message : $"unexpected failure ({e.GetType().Name})";

    void ConfirmRemoveAll()
    {
        int n = Tui.Engine.List().Count;
        Tui.ShowOverlay(new ConfirmDialog(Tui, "Remove all sandboxes?",
            $"Ends every session, then deletes all {n} sandbox profiles (orphans included). Project files and configs are not touched.",
            ("Remove all", () => Tui.Work("Removing…", Tui.Engine.RemoveAll,
                report =>
                {
                    Tui.Show(new MainScreen(Tui));
                    if (report.Profiles.FirstOrDefault(p => !p.Complete) is { } failed)
                        Tui.ShowOverlay(new MessageDialog(Tui, "Can't remove", CliFormat.RemoveIncomplete(failed)));
                },
                e => Tui.ShowOverlay(new MessageDialog(Tui, "Can't remove", Failure(e)))))));
    }
}
