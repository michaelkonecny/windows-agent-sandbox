using Sbx.Engine;

namespace Sbx.Tests;

/// <summary>An engine that records calls and answers from settable results.</summary>
internal sealed class FakeEngine : IEngine
{
    public List<string> Calls { get; } = [];
    public Exception? Throw { get; set; }
    public bool Installed { get; set; } = true;
    public IReadOnlyList<string> InstallWarnings { get; set; } = [];
    public StartPlan? Plan { get; set; }
    public int ExitCode { get; set; }
    public StopResult StopResult { get; set; } = new(0, 0);
    public SandboxStatus? StatusResult { get; set; }
    public IReadOnlyList<SandboxListing> Listing { get; set; } = [];
    public RemoveReport RemoveResult { get; set; } = new([]);
    public UninstallReport? UninstallResult { get; set; }
    public IReadOnlyList<ShellInfo> ShellList { get; set; } = [];
    public List<SandboxRef> Refs { get; } = [];

    T Call<T>(string name, Func<T> result)
    {
        Calls.Add(name);
        if (Throw is { } e) throw e;
        return result();
    }

    public bool IsInstalled => Installed;
    public IReadOnlyList<string> Install() => Call("install", () => InstallWarnings);
    public string Init(string projectFolder) => Call($"init {projectFolder}", () => Path.Combine(projectFolder, @".sandbox\config.json"));
    public StartPlan PrepareStart(SandboxRef sandbox) { Refs.Add(sandbox); return Call("prepare", () => Plan ?? NewPlan(sandbox)); }
    public int RunSession(StartPlan plan, CancellationToken stop) => Call("run", () => ExitCode);
    public StopResult Stop(SandboxRef sandbox) { Refs.Add(sandbox); return Call("stop", () => StopResult); }
    public SandboxStatus Status(SandboxRef sandbox) { Refs.Add(sandbox); return Call("status", () => StatusResult!); }
    public IReadOnlyList<SandboxListing> List() => Call("list", () => Listing);
    public RemoveReport Remove(SandboxRef sandbox) { Refs.Add(sandbox); return Call("rm", () => RemoveResult); }
    public RemoveReport RemoveOrphan(string profileId) => Call($"rm-orphan {profileId}", () => RemoveResult);
    public RemoveReport RemoveAll() => Call("rm-all", () => RemoveResult);
    public UninstallReport Uninstall() => Call("uninstall", () => UninstallResult!);
    public ConfigDocument OpenConfig(string configPath) => Call("open-config", () => ConfigDocument.Open(configPath));
    public void SaveConfig(ConfigDocument doc) => Call("save-config", () => { doc.Save(); return 0; });
    public IReadOnlyList<ShellInfo> Shells() => Call("shells", () => ShellList);

    public static StartPlan NewPlan(SandboxRef sandbox, bool another = false, params string[] warnings) =>
        new(new SandboxConfig(sandbox.NormalizedFolder, sandbox.EffectiveConfigPath, [], ShellKind.Cmd, NetworkPreset.None, new Dictionary<string, EnvValue>()),
            new SandboxEntry("abc1234567", sandbox.NormalizedFolder, sandbox.EffectiveConfigPath, null, ProfilePaths.For(@"C:\data\p\abc1234567")),
            EnvironmentBuilder.Resolve(new SandboxConfig("", "", [], ShellKind.Cmd, NetworkPreset.None, new Dictionary<string, EnvValue>())),
            another, warnings);
}
