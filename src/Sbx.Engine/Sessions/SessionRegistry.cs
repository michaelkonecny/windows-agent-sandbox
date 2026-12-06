using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sbx.Engine;

/// <summary>Tracks live sessions (records under <c>sessions\</c>) and stops them: signal, grace, then terminate the host.</summary>
public sealed class SessionRegistry
{
    readonly DataFolder data;
    readonly ISessionProcesses processes;
    readonly TimeProvider time;

    public SessionRegistry(DataFolder data) : this(data, SystemSessionProcesses.Instance, TimeProvider.System) { }

    internal SessionRegistry(DataFolder data, ISessionProcesses processes, TimeProvider time)
    {
        this.data = data;
        this.processes = processes;
        this.time = time;
    }

    public static string StopEventName(string sessionId) => $@"Local\sbx-stop-{sessionId}";

    /// <summary>
    /// Records a session hosted by this process, before its container starts (so a stop can reach it from the start);
    /// the handle's stop event is what <see cref="StopAll"/> sets; <see cref="SessionHandle.SetContainerPid"/> adds the container.
    /// </summary>
    public SessionHandle Register(string sandboxId, ushort? proxyPort)
    {
        string id = Guid.NewGuid().ToString("N")[..12];
        uint hostPid = (uint)Environment.ProcessId;
        var hostStart = processes.StartTime(hostPid) ?? throw new InvalidOperationException("cannot read this process's start time");
        var stop = NamedEvent.Create(StopEventName(id));
        var record = new SessionRecord(id, sandboxId, hostPid, hostStart, 0, proxyPort, StopEventName(id));
        Directory.CreateDirectory(data.Sessions);
        string path = RecordPath(id);
        Write(path, record);
        return new SessionHandle(id, stop, path, pid => Write(path, record with { ContainerPid = pid }));
    }

    /// <summary>Live sessions of one sandbox; prunes records whose host is gone (or whose PID now belongs to another process).</summary>
    public IReadOnlyList<SessionInfo> Live(string sandboxId) => [.. LiveAll().Where(s => s.SandboxId == sandboxId)];

    public IReadOnlyList<SessionInfo> LiveAll()
    {
        if (!Directory.Exists(data.Sessions)) return [];
        var live = new List<SessionInfo>();
        foreach (string file in Directory.EnumerateFiles(data.Sessions, "*.json"))
        {
            var r = Read(file);
            if (r is null) continue;
            if (processes.StartTime(r.HostPid) is { } started && Math.Abs((started - r.HostStart).TotalSeconds) < 1)
                live.Add(new SessionInfo(r.SessionId, r.SandboxId, r.HostPid, r.HostStart, r.ContainerPid, r.ProxyPort, r.StopEvent));
            else
                TryDelete(file);
        }
        return [.. live.OrderBy(s => s.HostStart)];
    }

    /// <summary>Sets each session's stop event, waits up to <paramref name="grace"/> for the hosts to exit, then terminates the rest.</summary>
    public StopResult StopAll(string sandboxId, TimeSpan grace)
    {
        var sessions = Live(sandboxId);
        foreach (var s in sessions) processes.SignalStop(s.StopEvent);
        var deadline = time.GetUtcNow() + grace;
        int killed = 0;
        foreach (var s in sessions)
        {
            var remaining = deadline - time.GetUtcNow();
            if (!processes.WaitForExit(s.HostPid, remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining))
            {
                processes.Terminate(s.HostPid);
                killed++;
            }
            TryDelete(RecordPath(s.SessionId));
        }
        return new StopResult(sessions.Count, killed);
    }

    string RecordPath(string id) => Path.Combine(data.Sessions, id + ".json");

    static void Write(string path, SessionRecord record)
    {
        string tmp = $"{path}.tmp-{Guid.NewGuid():N}";
        File.WriteAllText(tmp, JsonSerializer.Serialize(record));
        File.Move(tmp, path, overwrite: true);
    }

    static SessionRecord? Read(string file)
    {
        try { return JsonSerializer.Deserialize<SessionRecord>(File.ReadAllText(file)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    sealed record SessionRecord(
        [property: JsonPropertyName("sessionId")] string SessionId,
        [property: JsonPropertyName("sandboxId")] string SandboxId,
        [property: JsonPropertyName("hostPid")] uint HostPid,
        [property: JsonPropertyName("hostStart")] DateTimeOffset HostStart,
        [property: JsonPropertyName("containerPid")] uint ContainerPid,
        [property: JsonPropertyName("proxyPort")] ushort? ProxyPort,
        [property: JsonPropertyName("stopEvent")] string StopEvent);
}
