using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;

namespace Sbx;

/// <summary>After uninstall: names the install folder to delete; Enter exits.</summary>
internal sealed class UninstalledScreen(Tui tui, string installFolder) : TuiScreen(tui)
{
    protected override void Fill(View content)
    {
        foreach (var (line, i) in MessageDialog.Wrap($"sbx uninstalled. Delete the install folder: {installFolder}", 74).Select((l, i) => (l, i)))
            content.Add(Ui.Label(line, 1, 1 + i));
        content.Add(Ui.Label("Enter to exit", 1, Pos.AnchorEnd(1)));
    }

    public override bool OnKey(Key key)
    {
        if (key != Key.Enter) return false;
        Tui.Exit();
        return true;
    }
}
