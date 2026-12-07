using Sbx.Engine;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sbx;

/// <summary>sbx settings: Remove all sandboxes, Uninstall — each behind a confirm.</summary>
internal sealed class SbxSettingsScreen(Tui tui) : TuiScreen(tui)
{
    Button? first;

    protected override void Fill(View content)
    {
        content.Add(Ui.Label("Settings", 1, 0));
        content.Add(first = Ui.Button("Remove all sandboxes", 2, 2, ConfirmRemoveAll));
        content.Add(Ui.Button("Uninstall", 2, 3, ConfirmUninstall));
        content.Add(Ui.Label("Esc to go back", 1, 5));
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

    void ConfirmUninstall() => Tui.ShowOverlay(new ConfirmDialog(Tui, "Uninstall sbx?",
        "Removes every sandbox and sbx's data folder. Project files and configs are not touched.",
        ("Uninstall", () => Tui.Work("Uninstalling…", Tui.Engine.Uninstall,
            u =>
            {
                Tui.Show(new UninstalledScreen(Tui, u.InstallFolder));
                if (!u.DataFolderRemoved)
                    Tui.ShowOverlay(new MessageDialog(Tui, "Not finished", $"could not remove sbx's data folder {u.DataFolder}; run `sbx uninstall` again"));
            },
            e => Tui.ShowOverlay(new MessageDialog(Tui, "Can't uninstall", Failure(e)))))));
}
