namespace Sbx.Engine;

/// <summary>Session log files <c>logs\session-&lt;id&gt;.log</c>; keeps the newest <see cref="Keep"/>.</summary>
internal static class SessionLogs
{
    public const int Keep = 50;

    public static string PathFor(DataFolder data, string sessionId) => Path.Combine(data.Logs, $"session-{sessionId}.log");

    /// <summary>Deletes all but the newest <paramref name="keep"/> session logs (by last write).</summary>
    public static void Prune(DataFolder data, int keep = Keep)
    {
        if (!Directory.Exists(data.Logs)) return;
        var old = new DirectoryInfo(data.Logs).EnumerateFiles("session-*.log")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Skip(keep);
        foreach (var f in old)
        {
            try { f.Delete(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
