using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;

namespace Sbx;

/// <summary>A modal box drawn over the current screen (dialogs). Rebuilt from its state like a screen.</summary>
internal abstract class TuiOverlay(Tui tui)
{
    protected Tui Tui { get; } = tui;

    public View View { get; private set; } = new();

    protected abstract int Width { get; }

    public View Build()
    {
        View = new View
        {
            X = Pos.Center(), Y = Pos.Center(), Width = Width, Height = Dim.Auto(), CanFocus = true,
            BorderStyle = LineStyle.Single, Arrangement = ViewArrangement.Overlapped,
        };
        Ui.InAccent(View.Border!.GetOrCreateView());
        Fill(View);
        return View;
    }

    protected abstract void Fill(View box);

    public virtual void Focus() => View.SetFocus();

    /// <summary>A key nothing focused handled. Esc closes by default.</summary>
    public virtual bool OnKey(Key key)
    {
        if (key != Key.Esc) return false;
        Close();
        return true;
    }

    protected void Close() => Tui.CloseOverlay(this);

    protected void Rebuild() => Tui.RebuildOverlay(this);
}
