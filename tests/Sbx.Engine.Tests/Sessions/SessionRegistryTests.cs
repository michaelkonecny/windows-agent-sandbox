using System.Diagnostics;
using System.Text.Json.Nodes;
using Sbx.Engine;

namespace Sbx.Engine.Tests.Sessions;

public sealed class SessionRegistryTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("sbx-sessions-").FullName;
    readonly DataFolder data;
    readonly FakeSessionProcesses processes = new();
    readonly ManualTime time = new();

    public SessionRegistryTests() => data = new DataFolder(root);

    public void Dispose() => Directory.Delete(root, recursive: true);

    static readonly DateTimeOffset T0 = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

    void WriteRecord(string id, string sandbox, uint hostPid, DateTimeOffset hostStart, uint containerPid = 900, ushort? port = null)
    {
        Directory.CreateDirectory(data.Sessions);
        File.WriteAllText(Path.Combine(data.Sessions, id + ".json"), new JsonObject
        {
            ["sessionId"] = id, ["sandboxId"] = sandbox, ["hostPid"] = hostPid, ["hostStart"] = hostStart.ToString("O"),
            ["containerPid"] = containerPid, ["proxyPort"] = port, ["stopEvent"] = $@"Local\sbx-stop-{id}",
        }.ToJsonString());
    }

    [Fact]
    [Trait("Category", "integration")]
    public void RegisterWritesARecordAndDisposingTheHandleRemovesIt()
    {
        var registry = new SessionRegistry(data);

        using (var handle = registry.Register("sbx1", 50123))
        {
            handle.SetContainerPid(4242);
            var record = JsonNode.Parse(File.ReadAllText(Path.Combine(data.Sessions, handle.SessionId + ".json")))!;
            Assert.Equal("sbx1", record["sandboxId"]!.GetValue<string>());
            Assert.Equal((uint)Environment.ProcessId, record["hostPid"]!.GetValue<uint>());
            Assert.NotNull(record["hostStart"]);
            Assert.Equal(4242u, record["containerPid"]!.GetValue<uint>());
            Assert.Equal(50123, record["proxyPort"]!.GetValue<int>());
            Assert.Equal($@"Local\sbx-stop-{handle.SessionId}", record["stopEvent"]!.GetValue<string>());

            var live = Assert.Single(registry.Live("sbx1"));
            Assert.Equal(handle.SessionId, live.SessionId);
            Assert.Equal((ushort)50123, live.ProxyPort);
            Assert.False(handle.StopRequested.WaitOne(0));
        }

        Assert.Empty(Directory.GetFiles(data.Sessions));
    }

    [Fact]
    public void LivePrunesGoneAndReusedPids()
    {
        processes.Running[100] = T0;
        processes.Running[200] = T0.AddMinutes(5);   // PID 200 reused by a later process
        WriteRecord("alive", "s", 100, T0);
        WriteRecord("gone", "s", 300, T0);
        WriteRecord("reused", "s", 200, T0);
        WriteRecord("other", "t", 100, T0);

        var live = new SessionRegistry(data, processes, time).Live("s");

        Assert.Equal(["alive"], live.Select(l => l.SessionId));
        Assert.False(File.Exists(Path.Combine(data.Sessions, "gone.json")));
        Assert.False(File.Exists(Path.Combine(data.Sessions, "reused.json")));
        Assert.True(File.Exists(Path.Combine(data.Sessions, "other.json")));
    }

    [Fact]
    public void StopAllSignalsEachSessionAndTerminatesOnlyHostsThatOutliveTheGrace()
    {
        processes.Running[100] = T0;
        processes.Running[200] = T0;
        processes.ExitsWhenSignalled.Add(100);
        WriteRecord("polite", "s", 100, T0);
        WriteRecord("stuck", "s", 200, T0);

        var result = new SessionRegistry(data, processes, time).StopAll("s", TimeSpan.FromSeconds(5));

        Assert.Equal([@"Local\sbx-stop-polite", @"Local\sbx-stop-stuck"], processes.Signalled.Order());
        Assert.Equal([200u], processes.Terminated);
        Assert.Equal(TimeSpan.FromSeconds(5), processes.TerminatedAfter);
        Assert.Equal(new StopResult(2, 1), result);
        Assert.Empty(Directory.GetFiles(data.Sessions));
    }

    [Fact]
    public void StopAllWithNoSessionsDoesNothing()
    {
        var result = new SessionRegistry(data, processes, time).StopAll("s", TimeSpan.FromSeconds(5));
        Assert.Equal(new StopResult(0, 0), result);
        Assert.Empty(processes.Signalled);
    }

    [Fact]
    [Trait("Category", "integration")]
    public void AStopEventSetByAnotherProcessIsSeen()
    {
        using var handle = new SessionRegistry(data).Register("sbx1", null);
        string name = $@"Local\sbx-stop-{handle.SessionId}";
        using var p = Process.Start(new ProcessStartInfo("powershell.exe",
            $"-NoProfile -NonInteractive -Command \"[void][System.Threading.EventWaitHandle]::OpenExisting('{name}').Set()\"")
            { CreateNoWindow = true, UseShellExecute = false })!;
        p.WaitForExit(30_000);
        Assert.Equal(0, p.ExitCode);
        Assert.True(handle.StopRequested.WaitOne(TimeSpan.FromSeconds(5)));
    }

    sealed class FakeSessionProcesses : ISessionProcesses
    {
        public Dictionary<uint, DateTimeOffset> Running { get; } = [];
        public HashSet<uint> ExitsWhenSignalled { get; } = [];
        public List<string> Signalled { get; } = [];
        public List<uint> Terminated { get; } = [];
        public TimeSpan? TerminatedAfter { get; private set; }
        TimeSpan waited;

        public DateTimeOffset? StartTime(uint pid) => Running.TryGetValue(pid, out var t) ? t : null;

        public bool SignalStop(string eventName) { Signalled.Add(eventName); return true; }

        public bool WaitForExit(uint pid, TimeSpan timeout)
        {
            if (ExitsWhenSignalled.Contains(pid)) { Running.Remove(pid); return true; }
            waited += timeout;
            return false;
        }

        public void Terminate(uint pid) { Terminated.Add(pid); TerminatedAfter = waited; Running.Remove(pid); }
    }
}
