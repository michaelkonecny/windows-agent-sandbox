using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;

namespace Sbx;

/// <summary>One full screen of the TUI. Its views are rebuilt from its state by <see cref="Build"/> — after a hand-over too.</summary>
internal abstract class TuiScreen(Tui tui)
{
    protected Tui Tui { get; } = tui;

    /// <summary>The screen's content; the controller puts it inside the window.</summary>
    public View View { get; private set; } = new();

    /// <summary>Creates fresh views from the screen's state; <see cref="Fill"/> adds them.</summary>
    public View Build()
    {
        View = new View { Width = Dim.Fill(), Height = Dim.Fill(), CanFocus = true, TabStop = TabBehavior.TabGroup };
        Fill(View);
        return View;
    }

    protected abstract void Fill(View content);

    /// <summary>Puts focus where the screen wants it after a build.</summary>
    public virtual void Focus() => View.SetFocus();

    /// <summary>A key nothing focused handled; true when the screen used it.</summary>
    public virtual bool OnKey(Key key) => false;

    /// <summary>The 2 s refresh tick.</summary>
    public virtual void Refresh() { }

    /// <summary>Edits the screen would lose on leaving (Sandbox settings).</summary>
    public virtual bool HasUnsavedChanges => false;

    /// <summary>Ctrl+C with unsaved changes: ask, then quit (or stay).</summary>
    public virtual void ConfirmQuit() => Tui.Exit();

    protected void Rebuild() => Tui.Rebuild(this);
}
