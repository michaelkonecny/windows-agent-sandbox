using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.Testing;
using Terminal.Gui.Time;

namespace Sbx.Tests;

/// <summary>
/// The TUI headless at 80×24 on Terminal.Gui's ANSI driver: keys in through the input injector, screen text out of the
/// driver's buffer, time moved by hand.
/// </summary>
internal sealed class TuiHarness : IDisposable
{
    public const int Cols = 80, Rows = 24;

    readonly IApplication app;
    readonly SessionToken token;

    public FakeEngine Engine { get; }
    public FakeScheduler Scheduler { get; } = new();
    public FakeSessionHost Host { get; } = new();
    public Tui Tui { get; }

    public TuiHarness(FakeEngine engine, string cwd)
    {
        Engine = engine;
        app = Application.Create(new VirtualTimeProvider());
        app.Init(DriverRegistry.Names.ANSI);
        app.Driver!.SetScreenSize(Cols, Rows);
        Tui = new Tui(engine, Host, Scheduler, cwd);
        token = app.Begin(Tui.Attach(app))!;
    }

    public void Press(Key key) => app.InjectKey(key);

    public void Press(params Key[] keys)
    {
        foreach (var k in keys) Press(k);
    }

    /// <summary>Types text one key per character.</summary>
    public void Type(string text)
    {
        foreach (char c in text) Press(new Key(c));
    }

    /// <summary>Presses ↓ until the focused row's text starts with <paramref name="text"/>.</summary>
    public void FocusRow(string text)
    {
        for (int i = 0; i < 30 && !(Tui.Screen?.View.MostFocused?.Text.StartsWith(text) ?? false); i++) Press(Key.CursorDown);
        Assert.StartsWith(text, Tui.Screen?.View.MostFocused?.Text ?? "");
    }

    public void Advance(TimeSpan by) => Scheduler.Advance(by);

    /// <summary>The 2 s refresh.</summary>
    public void Tick() => Advance(Tui.RefreshEvery);

    /// <summary>The 80×24 screen as text, one line per row.</summary>
    public string Screen
    {
        get
        {
            app.Driver!.SetScreenSize(Cols, Rows);
            app.LayoutAndDraw(true);
            return app.Driver.ToString()!.Replace("\r", "");
        }
    }

    /// <summary>Column and row of the first on-screen occurrence of <paramref name="text"/> (at or below <paramref name="fromRow"/>).</summary>
    public (int Col, int Row) Find(string text, int fromRow = 0)
    {
        var lines = Screen.Split('\n');
        for (int row = fromRow; row < lines.Length; row++)
        {
            int col = lines[row].IndexOf(text, StringComparison.Ordinal);
            if (col >= 0) return (col, row);
        }
        throw new Xunit.Sdk.XunitException($"no '{text}' on screen:\n{string.Join('\n', lines)}");
    }

    /// <summary>The drawn colors and style of one cell (draw with <see cref="Screen"/> or <see cref="Find"/> first).</summary>
    public Terminal.Gui.Drawing.Attribute CellAt(int col, int row) => app.Driver!.Contents![row, col].Attribute!.Value;

    /// <summary>The drawn colors of the first character of <paramref name="text"/>.</summary>
    public Terminal.Gui.Drawing.Attribute CellOf(string text, int fromRow = 0)
    {
        var (col, row) = Find(text, fromRow);
        return CellAt(col, row);
    }

    public void Dispose()
    {
        app.End(token);
        app.Dispose();
    }
}
