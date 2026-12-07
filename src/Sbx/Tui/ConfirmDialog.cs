using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sbx;

/// <summary>
/// The one yes/no dialog (TUI spec, Confirm dialog): title, message, buttons in a row with Cancel first and focused;
/// ←/→ or Tab move, Enter presses, Esc = Cancel.
/// </summary>
internal sealed class ConfirmDialog(Tui tui, string title, string message, params (string Label, Action Chosen)[] actions) : TuiOverlay(tui)
{
    readonly List<Button> buttons = [];

    protected override int Width => 54;

    protected override void Fill(View box)
    {
        buttons.Clear();
        box.Add(Ui.Label(title, 1, 0));
        var lines = MessageDialog.Wrap(message, Width - 4);
        for (int i = 0; i < lines.Count; i++) box.Add(Ui.Label(lines[i], 1, 2 + i));
        int y = 3 + lines.Count;
        Pos x = 1;
        foreach (var (label, chosen) in actions.Prepend(("Cancel", () => { })))
        {
            var b = Ui.Button(label, x, y, () => { Close(); chosen(); });
            buttons.Add(b);
            box.Add(b);
            x = Pos.Right(b) + 2;
        }
        box.Add(Ui.Label("Enter to choose  Esc to cancel", 1, y + 2));
    }

    public override void Focus() => buttons[0].SetFocus();

    public override bool OnKey(Key key)
    {
        int at = buttons.FindIndex(b => b.HasFocus);
        if (key == Key.CursorRight && at < buttons.Count - 1) { buttons[at + 1].SetFocus(); return true; }
        if (key == Key.CursorLeft && at > 0) { buttons[at - 1].SetFocus(); return true; }
        return base.OnKey(key);
    }
}
