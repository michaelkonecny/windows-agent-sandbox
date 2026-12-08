using Microsoft.Extensions.Logging;
using Sbx.Engine;

namespace Sbx;

/// <summary>Composition root of the command line: logging, the engine, the CLI.</summary>
internal static class CliApp
{
    static ILogger? unexpected;

    public static int Run(string[] args)
    {
        DataFolder data;
        try { data = DataFolder.Default(); }
        catch (SbxException e)
        {
            Console.Error.WriteLine($"error: {e.Message}");
            return 1;
        }
        string logPath = Path.Combine(data.Logs, "sbx.log");
        bool verbose = args.Contains("--verbose") || args.Contains("-v");
        using var logs = LoggerFactory.Create(b =>
        {
            b.AddProvider(new FileLoggerProvider(logPath));
            if (verbose) b.AddProvider(new StderrLoggerProvider());
        });
        unexpected = logs.CreateLogger("Cli");
        try
        {
            var engine = new SandboxEngine(logs);
            return new Cli(engine, Console.Out, Console.Error, CliEnvironment.Process(logPath)).Run(args);
        }
        catch (Exception e)
        {
            LogUnexpected(e);
            Console.Error.WriteLine($"error: unexpected failure ({e.GetType().Name}); details in {logPath}");
            return 1;
        }
    }

    public static void LogUnexpected(Exception e) => unexpected?.LogError(e, "unexpected failure");

    /// <summary>A Setup hook (no UI, a time limit): every failure goes to the log, never out — Velopack can't act on it anyway.</summary>
    public static void RunHook(string name, Action<SandboxEngine> hook)
    {
        try
        {
            var data = DataFolder.Default();
            using var logs = LoggerFactory.Create(b => b.AddProvider(new FileLoggerProvider(Path.Combine(data.Logs, "sbx.log"))));
            var log = logs.CreateLogger("Hook");
            log.LogInformation("{Hook} hook", name);
            try { hook(new SandboxEngine(logs)); }
            catch (Exception e) { log.LogError(e, "{Hook} hook failed", name); }
        }
        catch (Exception) { }   // no data folder, no log: nothing more to do
    }
}
