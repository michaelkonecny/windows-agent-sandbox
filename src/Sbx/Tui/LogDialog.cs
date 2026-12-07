using System.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;

namespace Sbx;

/// <summary>The last 200 lines of a session log, scrollable with ↑/↓ and PgUp/PgDn; Esc closes.</summary>
internal sealed class LogDialog(Tui tui, string logPath) : TuiOverlay(tui)
{
    public const int Lines = 200;
    const int Height = 14;

    View? log;
    int top = -1;   // first line shown; -1 = the end

    protected override int Width => 76;

    protected override void Fill(View box)
    {
        var lines = Tail(logPath);
        box.Add(Ui.Label(logPath, 1, 0));
        log = new View { X = 1, Y = 2, Width = Dim.Fill(1), Height = Height, CanFocus = true, Text = string.Join("\n", lines) };
        log.SetContentSize(new Size(Math.Max(1, lines.Max(l => (int?)l.Length) ?? 1), Math.Max(lines.Count, 1)));
        if (top < 0) top = Math.Max(0, lines.Count - Height);
        log.Viewport = log.Viewport with { Y = top };
        box.Add(log);
        box.Add(Ui.Label("↑/↓ scroll  Esc to close", 1, Height + 3));
    }

    public override void Focus() => log?.SetFocus();

    public override bool OnKey(Key key)
    {
        int step = key == Key.CursorUp ? -1 : key == Key.CursorDown ? 1 : key == Key.PageUp ? -Height : key == Key.PageDown ? Height : 0;
        if (step == 0 || log is null) return base.OnKey(key);
        int max = Math.Max(0, log.GetContentSize().Height - Height);
        top = Math.Clamp(top + step, 0, max);
        log.Viewport = log.Viewport with { Y = top };
        return true;
    }

    static List<string> Tail(string path)
    {
        try
        {
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            var last = new Queue<string>();
            while (reader.ReadLine() is { } line)
            {
                last.Enqueue(line);
                if (last.Count > Lines) last.Dequeue();
            }
            return [.. last];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return [$"can't read the log: {e.Message}"]; }
    }
}
