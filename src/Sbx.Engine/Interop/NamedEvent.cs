namespace Sbx.Engine;

/// <summary>Named manual-reset events, e.g. <c>Local\sbx-stop-&lt;id&gt;</c>, shared between processes of one session.</summary>
internal static class NamedEvent
{
    public static EventWaitHandle Create(string name) => new(false, EventResetMode.ManualReset, name);

    /// <summary>Sets the event; false when no process holds it.</summary>
    public static bool TrySet(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var e)) return false;
        using (e) return e.Set();
    }
}
