using Sbx.Engine;

namespace Sbx;

/// <summary>The fullscreen UI (specs/tui) — placeholder until the TUI phase.</summary>
internal static class TuiApp
{
    public static int Run(IEngine engine)
    {
        Console.WriteLine("The sbx TUI isn't available yet. Run `sbx --help` for the commands.");
        return 0;
    }
}
