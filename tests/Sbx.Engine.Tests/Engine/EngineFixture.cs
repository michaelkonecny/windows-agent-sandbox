using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Sbx.Engine;

namespace Sbx.Engine.Tests.EngineTests;

/// <summary>An engine over temp folders with a fake launcher, console and shell lookup.</summary>
internal sealed class EngineFixture : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("sbx-engine-").FullName;
    public DataFolder Data { get; }
    public InstallLayout Install { get; }
    public string Project { get; }
    public FakeShellHost Shells { get; } = new();
    public FakeLauncher Launcher { get; } = new();
    public FakeHostConsole Console { get; } = new() { InputIsConsole = false };
    public bool PlatformSupported { get; set; } = true;
    public FakeReleaseSource Releases { get; } = new();
    public FakeUserPathStore UserPath { get; } = new();
    public DateTimeOffset Now { get; set; } = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    public Dictionary<string, string> Variables { get; } = [];
    public int ProxiesStarted { get; private set; }
    public SandboxEngine Engine { get; }
    readonly List<Process> children = [];

    public EngineFixture()
    {
        Data = new DataFolder(Path.Combine(Root, "data"));
        Install = new InstallLayout(Directory.CreateDirectory(Path.Combine(Root, "install")).FullName);
        Directory.CreateDirectory(Path.GetDirectoryName(Install.BashExe)!);
        File.WriteAllText(Install.BashExe, "");
        Project = Directory.CreateDirectory(Path.Combine(Root, "code", "app")).FullName;
        Shells.Files.Add(Install.BashExe);
        Shells.Files.Add(Path.Combine(Environment.SystemDirectory, "cmd.exe"));
        Shells.Variables["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Launcher.OnSpawn = () => Task.Delay(20).ContinueWith(_ => Launcher.Process.Exit(0));

        Engine = new SandboxEngine(new EngineHost(Data, Install, Shells,
            () => { if (!PlatformSupported) throw new NotSupportedHost($"unsupported host: {ContainerPlatform.Requirement}"); },
            Launcher, Console, NullLoggerFactory.Instance,
            async (log, ct) => { ProxiesStarted++; return await SessionProxy.StartAsync(new FakeProxyUpstream(), log, ct); },
            () => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                ["PATH"] = Environment.SystemDirectory,
            },
            Releases, UserPath, () => Now, name => Variables.GetValueOrDefault(name)));
    }

    public SandboxRef Ref => new(Project, null);

    public void MarkInstalled()
    {
        Directory.CreateDirectory(Data.Root);
        File.WriteAllText(Data.InstalledMarker, new JsonObject { ["installFolder"] = Install.Folder }.ToJsonString());
    }

    public string WriteConfig(string json, string? project = null)
    {
        string path = SandboxRef.DefaultConfigPath(project ?? Project);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
        return path;
    }

    public void ReadyToStart(string json = """{ "mounts": [ { "source": ".", "mode": "rw" } ], "shell": "cmd" }""")
    {
        MarkInstalled();
        WriteConfig(json);
    }

    /// <summary>A live session hosted by a throwaway child process (never this test process: a stop would terminate it).</summary>
    public (Process Host, string SessionId) FakeLiveSession(string sandboxId, ushort? port = null, uint containerPid = 777)
    {
        var p = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c ping -n 120 127.0.0.1 >nul") { CreateNoWindow = true, UseShellExecute = false })!;
        children.Add(p);
        string id = Guid.NewGuid().ToString("N")[..12];
        Directory.CreateDirectory(Data.Sessions);
        File.WriteAllText(Path.Combine(Data.Sessions, id + ".json"), new JsonObject
        {
            ["sessionId"] = id, ["sandboxId"] = sandboxId, ["hostPid"] = (uint)p.Id,
            ["hostStart"] = ProcessProbe.StartTime((uint)p.Id)!.Value.ToString("O"),
            ["containerPid"] = containerPid, ["proxyPort"] = port, ["stopEvent"] = SessionRegistry.StopEventName(id),
        }.ToJsonString());
        return (p, id);
    }

    public void Dispose()
    {
        foreach (var p in children) { try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } p.Dispose(); }
        TempTree.Delete(Root);
    }

    sealed class FakeProxyUpstream : IUpstream
    {
        public Task<System.Net.IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Task.FromResult(Array.Empty<System.Net.IPAddress>());
        public Task<Stream> ConnectAsync(System.Net.IPEndPoint endpoint, CancellationToken ct) => throw new IOException("no upstream in tests");
    }
}
