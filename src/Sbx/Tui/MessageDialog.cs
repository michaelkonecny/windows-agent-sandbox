using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;

namespace Sbx;

/// <summary>A message (refusal, failure, warnings); Enter or Esc dismisses. With a log path: <c>[ View log ]</c>.</summary>
internal sealed class MessageDialog(Tui tui, string title, string message, string? logPath = null, Action? dismissed = null) : TuiOverlay(tui)
{
    protected override int Width => 74;

    protected override void Fill(View box)
    {
        box.Add(Ui.Label(title, 1, 0));
        var lines = Wrap(message, Width - 4);
        for (int i = 0; i < lines.Count; i++) box.Add(Ui.Label(lines[i], 1, 2 + i));
        int y = 3 + lines.Count;
        if (logPath is not null)
            box.Add(Ui.Button("View log", 1, y, () => Tui.ShowOverlay(new LogDialog(Tui, logPath))));
        box.Add(Ui.Label(logPath is null ? "Enter or Esc to dismiss" : "Enter to view the log  Esc to dismiss", 1, y + (logPath is null ? 0 : 2)));
    }

    public override bool OnKey(Key key)
    {
        if (key != Key.Esc && key != Key.Enter) return false;
        Close();
        dismissed?.Invoke();
        return true;
    }

    /// <summary>Splits on newlines, then wraps at word boundaries to <paramref name="width"/>.</summary>
    public static List<string> Wrap(string text, int width)
    {
        var lines = new List<string>();
        foreach (string paragraph in text.Replace("\r", "").Split('\n'))
        {
            string line = "";
            foreach (string word in paragraph.Split(' '))
            {
                if (line.Length > 0 && line.Length + 1 + word.Length > width) { lines.Add(line); line = ""; }
                line = line.Length == 0 ? word : line + " " + word;
                while (line.Length > width) { lines.Add(line[..width]); line = line[width..]; }
            }
            lines.Add(line);
        }
        return lines;
    }
}
