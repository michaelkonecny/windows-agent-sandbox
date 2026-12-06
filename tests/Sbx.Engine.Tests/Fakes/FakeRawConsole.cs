using System.Collections.Concurrent;
using System.Text;
using Sbx.Engine;

namespace Sbx.Engine.Tests;

/// <summary>Raw console whose input is a script of event batches; records what was written.</summary>
internal sealed class FakeRawConsole : IRawConsole
{
    readonly ConcurrentQueue<(Action? Before, IReadOnlyList<ConsoleEvent> Events)> script = new();
    readonly MemoryStream written = new();

    public (int Rows, int Cols)? Size { get; set; } = (24, 80);
    public bool Restored { get; private set; }
    public Exception? ThrowOnRead { get; set; }
    public string Written { get { lock (written) return Encoding.UTF8.GetString(written.ToArray()); } }

    public void Type(params ConsoleEvent[] events) => script.Enqueue((null, events));

    /// <summary>Runs <paramref name="before"/> when the runner reads this batch, then returns <paramref name="events"/>.</summary>
    public void TypeAfter(Action before, params ConsoleEvent[] events) => script.Enqueue((before, events));

    public (int Rows, int Cols)? WindowSize() => Size;

    public IReadOnlyList<ConsoleEvent> ReadEvents(int timeoutMs)
    {
        if (ThrowOnRead is { } e) throw e;
        if (script.TryDequeue(out var batch))
        {
            batch.Before?.Invoke();
            return batch.Events;
        }
        Thread.Sleep(Math.Min(timeoutMs, 10));
        return [];
    }

    public void Write(ReadOnlySpan<byte> bytes) { lock (written) written.Write(bytes); }

    public void Dispose() => Restored = true;
}
