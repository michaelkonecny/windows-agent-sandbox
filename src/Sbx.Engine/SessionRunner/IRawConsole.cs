namespace Sbx.Engine;

/// <summary>The host console in raw VT mode for the VT relay; disposing restores its modes and code pages.</summary>
internal interface IRawConsole : IDisposable
{
    (int Rows, int Cols)? WindowSize();
    /// <summary>Waits up to <paramref name="timeoutMs"/> for input; returns what's queued (possibly nothing).</summary>
    IReadOnlyList<ConsoleEvent> ReadEvents(int timeoutMs);
    void Write(ReadOnlySpan<byte> bytes);
}
