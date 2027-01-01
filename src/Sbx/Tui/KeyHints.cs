using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Sbx;

/// <summary>
/// A key-hint line (<c>Enter start  Del remove</c>): hints are the double-space-separated parts; each hint's key — its text
/// up to the first space — is drawn bold in the accent, the rest in the normal colors (TUI spec, Accent color).
/// </summary>
internal sealed class KeyHints : Label
{
    /// <summary>The line cut into runs: (text, is a key).</summary>
    public static IEnumerable<(string Text, bool Key)> Split(string line)
    {
        string[] hints = line.Split("  ");
        for (int i = 0; i < hints.Length; i++)
        {
            string hint = hints[i];
            int space = hint.IndexOf(' ');
            string key = space < 0 ? hint : hint[..space];
            if (key.Length > 0) yield return (key, true);
            string rest = hint[key.Length..] + (i < hints.Length - 1 ? "  " : "");
            if (rest.Length > 0) yield return (rest, false);
        }
    }

    protected override bool OnDrawingText(DrawContext? context)
    {
        var normal = GetAttributeForRole(VisualRole.Normal);
        var key = new Attribute(Ui.Accent, normal.Background, TextStyle.Bold);
        int x = 0;
        foreach (var (text, isKey) in Split(Text))
        {
            SetAttribute(isKey ? key : normal);
            AddStr(x, 0, text);
            x += text.Length;
        }
        return true;   // drawn: skip the label's own text drawing
    }
}
