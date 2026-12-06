namespace Sbx.Engine;

/// <summary>A registered session, owned by its session host: the stop event to wait on; disposing removes the record.</summary>
public sealed class SessionHandle : IDisposable
{
    readonly EventWaitHandle stop;
    readonly string recordPath;
    readonly Action<uint> setContainerPid;

    internal SessionHandle(string sessionId, EventWaitHandle stop, string recordPath, Action<uint> setContainerPid)
    {
        SessionId = sessionId;
        this.stop = stop;
        this.recordPath = recordPath;
        this.setContainerPid = setContainerPid;
    }

    public string SessionId { get; }

    /// <summary>Set by <c>sbx stop</c> (or the TUI) to end the session.</summary>
    public WaitHandle StopRequested => stop;

    /// <summary>Adds the container's PID to the record once it runs.</summary>
    public void SetContainerPid(uint pid) => setContainerPid(pid);

    public void Dispose()
    {
        try { File.Delete(recordPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        stop.Dispose();
    }
}
