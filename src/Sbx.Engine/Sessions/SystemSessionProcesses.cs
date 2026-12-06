namespace Sbx.Engine;

internal sealed class SystemSessionProcesses : ISessionProcesses
{
    public static SystemSessionProcesses Instance { get; } = new();

    public DateTimeOffset? StartTime(uint pid) => ProcessProbe.StartTime(pid);

    public bool SignalStop(string eventName) => NamedEvent.TrySet(eventName);

    public bool WaitForExit(uint pid, TimeSpan timeout) => ProcessProbe.WaitForExit(pid, timeout);

    public void Terminate(uint pid) => ProcessProbe.Terminate(pid);
}
