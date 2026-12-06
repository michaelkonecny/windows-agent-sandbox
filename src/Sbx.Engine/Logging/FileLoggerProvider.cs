using Microsoft.Extensions.Logging;

namespace Sbx.Engine;

/// <summary>Appends log lines to one file; opens it per write, so the data folder can be deleted while sbx runs.</summary>
public sealed class FileLoggerProvider(string path) : ILoggerProvider
{
    readonly object gate = new();

    public string Path { get; } = path;

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose() { }

    internal void Write(string line)
    {
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                using var f = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                using var w = new StreamWriter(f);
                w.WriteLine(line);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // logging never fails a command
        }
    }

    sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            string name = category[(category.LastIndexOf('.') + 1)..];
            provider.Write($"{DateTimeOffset.UtcNow:O} [{Environment.ProcessId}] {logLevel,-11} {name}: {formatter(state, exception)}"
                + (exception is null ? "" : Environment.NewLine + exception));
        }
    }
}
