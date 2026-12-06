using System.Text;

namespace Sbx.Engine;

/// <summary>
/// Console input events → bytes for the container. In VT input mode the console has already turned keys into
/// escape sequences: each key-down carries one UTF-16 unit. Key-ups and bare modifiers carry none. Keeps a high
/// surrogate until its pair arrives, also across reads.
/// </summary>
internal sealed class ConsoleInputEncoder
{
    char? pendingHigh;

    /// <summary><paramref name="size"/> is asked on a resize event only; null skips it.</summary>
    public byte[] Encode(IEnumerable<ConsoleEvent> events, Func<(int Rows, int Cols)?> size)
    {
        var bytes = new List<byte>();
        foreach (var e in events)
        {
            if (e.Kind == ConsoleEventKind.Key && e.KeyDown && e.Char != '\0')
            {
                for (int i = 0; i < Math.Max(1, e.Repeat); i++) AddChar(e.Char, bytes);
            }
            else if (e.Kind == ConsoleEventKind.Resize && size() is { } s)
                bytes.AddRange(ResizeRequest.Encode(s.Rows, s.Cols));
        }
        return [.. bytes];
    }

    void AddChar(char c, List<byte> bytes)
    {
        if (char.IsHighSurrogate(c)) { pendingHigh = c; return; }
        if (char.IsLowSurrogate(c))
        {
            if (pendingHigh is { } high) bytes.AddRange(Encoding.UTF8.GetBytes([high, c]));
            pendingHigh = null;
            return;
        }
        pendingHigh = null;
        bytes.AddRange(Encoding.UTF8.GetBytes([c]));
    }
}
