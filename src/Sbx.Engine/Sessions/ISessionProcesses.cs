namespace Sbx.Engine;

/// <summary>Process and event probes the registry needs; faked in tests.</summary>
internal interface ISessionProcesses
{
    /// <summary>Start time of a running process; null when none runs with that PID.</summary>
    DateTimeOffset? StartTime(uint pid);
    bool SignalStop(string eventName);
    bool WaitForExit(uint pid, TimeSpan timeout);
    void Terminate(uint pid);
}
