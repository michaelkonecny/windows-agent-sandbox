namespace Sbx;

/// <summary>Hands the terminal to a session and takes it back (TUI spec, Start).</summary>
internal interface ISessionHost
{
    /// <summary>
    /// Releases the terminal, runs <paramref name="session"/> on it, retakes it, then calls <paramref name="done"/> with the
    /// exit code or <paramref name="failed"/> with what the session threw — both once the TUI is drawable again.
    /// </summary>
    void HandOver(Func<int> session, Action<int> done, Action<Exception> failed);
}
