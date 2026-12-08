using Sbx.Engine;

namespace Sbx;

/// <summary>What the CLI needs from its process; faked in tests.</summary>
internal sealed record CliEnvironment(
    string CurrentDirectory,
    bool InputIsTerminal,
    bool OutputIsTerminal,
    string LogPath,
    Action<TimeSpan> Delay,
    Func<IEngine, int> RunTui,
    Action SpawnUpdateCheck)
{
    public static CliEnvironment Process(string logPath) => new(
        Environment.CurrentDirectory,
        !Console.IsInputRedirected,
        !Console.IsOutputRedirected,
        logPath,
        Thread.Sleep,
        TuiApp.Run,
        UpdateCheckProcess.Spawn);
}
