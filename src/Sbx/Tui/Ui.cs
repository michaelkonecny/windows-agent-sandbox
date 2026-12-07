using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sbx;

/// <summary>View factories with the TUI's conventions (no button shadows, text at fixed rows).</summary>
internal static class Ui
{
    public const string Logo =
        "      █\n" +
        "▗█▀▀  █▛▀▙▖ ▝▚▄  ▄▛\n" +
        " ▀▀█▖ █▌ █▌  ▗▟▀▜▄   ▖\n" +
        "▝▀▀▀  ▀▀▀▘ ▝▀▘   ▝▀▀▀";

    public const int LogoHeight = 4;

    /// <summary>No hotkey marker: names and paths with <c>_</c> show as written.</summary>
    public static readonly System.Text.Rune NoHotKey = new(0xFFFF);

    public static Label Label(string text, Pos x, Pos y) => new() { Text = text, X = x, Y = y, HotKeySpecifier = NoHotKey };

    /// <summary>Adds <paramref name="text"/> wrapped at <paramref name="width"/> from row <paramref name="y"/>; returns the next free row.</summary>
    public static int Wrapped(View into, string text, int x, int y, int width)
    {
        foreach (string line in MessageDialog.Wrap(text, width)) into.Add(Label(line, x, y++));
        return y;
    }

    /// <summary>A label pinned to the right edge of its container, ending <paramref name="margin"/> columns before it.</summary>
    public static Label Right(string text, Pos y, int margin = 1) => new() { Text = text, X = Pos.AnchorEnd(text.Length + margin), Y = y, HotKeySpecifier = NoHotKey };

    public static Button Button(string text, Pos x, Pos y, Action pressed)
    {
        var b = new Button { Text = text, X = x, Y = y, ShadowStyle = ShadowStyles.None, HotKeySpecifier = NoHotKey };
        b.Accepting += (_, e) => { e.Handled = true; pressed(); };
        return b;
    }

    /// <summary>A focusable one-line row (settings rows, list rows) that does nothing on its own.</summary>
    public static View Row(string text, Pos x, Pos y) => new()
    {
        Text = text, X = x, Y = y, Width = Dim.Fill(1), Height = 1, CanFocus = true, HotKeySpecifier = NoHotKey,
    };

    /// <summary>Tab / ↓ and Shift+Tab / ↑ move through <paramref name="views"/> in order (dialogs with text fields).</summary>
    public static void Cycle(params View[] views)
    {
        foreach (var v in views)
            v.KeyDown += (_, key) =>
            {
                int step = key == Terminal.Gui.Input.Key.Tab || key == Terminal.Gui.Input.Key.CursorDown ? 1
                    : key == Terminal.Gui.Input.Key.Tab.WithShift || key == Terminal.Gui.Input.Key.CursorUp ? -1 : 0;
                if (step == 0) return;
                int i = Array.IndexOf(views, v);
                views[(i + step + views.Length) % views.Length].SetFocus();
                key.Handled = true;
            };
    }

    /// <summary>
    /// A text field <paramref name="width"/> columns wide; Enter calls <paramref name="submitted"/>. Absolute width on purpose:
    /// a field sized later (<c>Dim.Fill</c>) shows its preset text scrolled to the end.
    /// </summary>
    public static TextField Field(string text, Pos x, Pos y, int width, Action submitted)
    {
        var f = new TextField { Text = text, X = x, Y = y, Width = width };
        f.Accepting += (_, e) => { e.Handled = true; submitted(); };
        return f;
    }
}
