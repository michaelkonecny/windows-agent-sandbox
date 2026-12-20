using Sbx.Engine;

namespace Sbx.Tests;

/// <summary>
/// An in-memory engine: records every call; keeps sandboxes and orphans (<see cref="Listing"/>) and removes them as asked;
/// config files are real files the test writes. Scriptable: a global <see cref="Throw"/>, per-call <see cref="ThrowOn"/>,
/// <see cref="Session"/> for what a session does.
/// </summary>
internal sealed class FakeEngine : IEngine
{
    public List<string> Calls { get; } = [];
    public Exception? Throw { get; set; }
    /// <summary>Thrown by the call whose name (first word of its <see cref="Calls"/> entry) is the key.</summary>
    public Dictionary<string, Exception> ThrowOn { get; } = [];
    public bool Installed { get; set; } = true;
    public IReadOnlyList<string> InstallWarnings { get; set; } = [];
    public StartPlan? Plan { get; set; }
    public bool AnotherSessionRunning { get; set; }
    public int ExitCode { get; set; }
    /// <summary>What <see cref="RunSession"/> does; default: return <see cref="ExitCode"/>.</summary>
    public Func<int>? Session { get; set; }
    public StopResult StopResult { get; set; } = new(0, 0);
    public SandboxStatus? StatusResult { get; set; }
    public IReadOnlyList<SessionInfo> LiveSessions { get; set; } = [];
    public long ProfileSize { get; set; } = 240L * 1024 * 1024;
    public IReadOnlyList<SandboxListing> Listing { get; set; } = [];
    public RemoveReport? RemoveResult { get; set; }
    public UninstallReport? UninstallResult { get; set; }
    public IReadOnlyList<ShellInfo> ShellList { get; set; } = [];
    public List<SandboxRef> Refs { get; } = [];
    public ConfigDocument? Saved { get; private set; }

    T Call<T>(string name, Func<T> result)
    {
        Calls.Add(name);
        if (Throw is { } e) throw e;
        if (ThrowOn.TryGetValue(name.Split(' ')[0], out var specific)) throw specific;
        return result();
    }

    public bool IsInstalled => Installed;
    public IReadOnlyList<string> Install() => Call("install", () => { Installed = true; return InstallWarnings; });

    public string Init(string projectFolder) => Call($"init {projectFolder}", () =>
    {
        string path = Path.Combine(projectFolder, @".sbx\config.json");
        if (Directory.Exists(projectFolder))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, """{ "mounts": [ { "source": ".", "mode": "rw" } ], "shell": "git-bash", "network": "none" }""");
        }
        return path;
    });

    public StartPlan PrepareStart(SandboxRef sandbox)
    {
        Refs.Add(sandbox);
        return Call("prepare", () => Plan ?? NewPlan(sandbox, AnotherSessionRunning));
    }

    public int RunSession(StartPlan plan, CancellationToken stop) => Call("run", () => Session?.Invoke() ?? ExitCode);
    public StopResult Stop(SandboxRef sandbox) { Refs.Add(sandbox); return Call("stop", () => StopResult); }

    public SandboxStatus Status(SandboxRef sandbox)
    {
        Refs.Add(sandbox);
        return Call("status", () => StatusResult ?? StatusOf(sandbox));
    }

    SandboxStatus StatusOf(SandboxRef sandbox)
    {
        var row = Listing.OfType<SandboxListing.Sandbox>().FirstOrDefault(s => Same(s.Ref, sandbox));
        var entry = row is null ? null : new SandboxEntry("abc1234567", sandbox.NormalizedFolder, sandbox.EffectiveConfigPath, row.LastStart, ProfilePaths.For(@"C:\data\p\abc1234567"));
        return new SandboxStatus(sandbox, entry, row?.State ?? new SandboxState.Stopped(), ProfileSize, row?.State is SandboxState.Running ? LiveSessions : []);
    }

    static bool Same(SandboxRef a, SandboxRef b) =>
        Paths.Equal(a.ProjectFolder, b.ProjectFolder) && Paths.Equal(a.EffectiveConfigPath, b.EffectiveConfigPath);

    public IReadOnlyList<SandboxListing> List() => Call("list", () => Listing);

    public RemoveReport Remove(SandboxRef sandbox)
    {
        Refs.Add(sandbox);
        return Call("rm", () =>
        {
            if (RemoveResult is { } r) return r;
            Listing = [.. Listing.Where(l => l is not SandboxListing.Sandbox s || !Same(s.Ref, sandbox))];
            return new RemoveReport([new RemovedProfile("abc1234567", sandbox, ProfileSize, true, [])]);
        });
    }

    public RemoveReport RemoveOrphan(string profileId) => Call($"rm-orphan {profileId}", () =>
    {
        if (RemoveResult is { } r) return r;
        Listing = [.. Listing.Where(l => l is not SandboxListing.OrphanProfile o || o.ProfileId != profileId)];
        return new RemoveReport([new RemovedProfile(profileId, null, 0, true, [])]);
    });

    public RemoveReport RemoveAll() => Call("rm-all", () =>
    {
        if (RemoveResult is { } r) return r;
        Listing = [];
        return new RemoveReport([]);
    });

    public UninstallReport Uninstall() => Call("uninstall", () => UninstallResult ?? new UninstallReport(new RemoveReport([]), true, @"C:\data", @"C:\tools\sbx"));
    public ConfigDocument OpenConfig(string configPath) => Call("open-config", () => ConfigDocument.Open(configPath));
    public void SaveConfig(ConfigDocument doc) => Call("save-config", () => { Saved = doc; doc.Save(); return 0; });

    /// <summary>Where <see cref="OpenSettings"/> reads <c>settings.json</c>; nothing is created until a save.</summary>
    public DataFolder SettingsData { get; set; } = new(Path.Combine(Path.GetTempPath(), $"sbx-fakeengine-{Guid.NewGuid():N}"));
    public SettingsDocument? SavedSettings { get; private set; }
    public SettingsDocument OpenSettings() => Call("open-settings", () => SettingsDocument.Open(SettingsData));
    public void SaveSettings(SettingsDocument doc) => Call("save-settings", () => { SavedSettings = doc; doc.Save(); return 0; });
    public IReadOnlyList<ShellInfo> Shells() => Call("shells", () => ShellList);

    public bool InstalledBySetup { get; set; }
    public string? UpdateNotice { get; set; }
    public bool UpdateCheckDue { get; set; }
    public void CheckForUpdate() => Call("check-update", () => 0);
    /// <summary>What <see cref="Update"/> returns; the progress it reports first.</summary>
    public UpdateResult UpdateOutcome { get; set; } = new("0.1.3", null);
    public IReadOnlyList<int> UpdateProgress { get; set; } = [];
    public UpdateResult Update(Action<string, string> starting, Action<int> progress) => Call("update", () =>
    {
        if (UpdateOutcome.Installed is { } next) starting(UpdateOutcome.Current, next);
        foreach (int p in UpdateProgress) progress(p);
        return UpdateOutcome;
    });
    public void AfterInstall() => Call("after-install", () => 0);
    public void BeforeUninstall() => Call("before-uninstall", () => 0);

    public static StartPlan NewPlan(SandboxRef sandbox, bool another = false, params string[] warnings) =>
        new(new SandboxConfig(sandbox.NormalizedFolder, sandbox.EffectiveConfigPath, [], ShellKind.Cmd, NetworkPreset.None, new Dictionary<string, EnvValue>()),
            new SandboxEntry("abc1234567", sandbox.NormalizedFolder, sandbox.EffectiveConfigPath, null, ProfilePaths.For(@"C:\data\p\abc1234567")),
            EnvironmentBuilder.Resolve(new SandboxConfig("", "", [], ShellKind.Cmd, NetworkPreset.None, new Dictionary<string, EnvValue>())),
            another, warnings);
}
