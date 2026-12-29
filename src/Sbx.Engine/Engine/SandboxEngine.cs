using Microsoft.Extensions.Logging;

namespace Sbx.Engine;

/// <summary>The engine: sequences the modules for each command. Stateless between calls — state lives in Profiles and Sessions.</summary>
public sealed class SandboxEngine : IEngine
{
    static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(5);

    readonly EngineHost host;
    readonly ProfileStore profiles;
    readonly SessionRegistry sessions;
    readonly BundleInstaller bundle;
    readonly ShellLocator shells;
    readonly UpdateCheck updates;
    readonly ILogger log;

    public SandboxEngine(ILoggerFactory logs) : this(EngineHost.Default(logs)) { }

    internal SandboxEngine(EngineHost host)
    {
        this.host = host;
        profiles = new ProfileStore(host.Data);
        sessions = new SessionRegistry(host.Data);
        bundle = new BundleInstaller(host.Install, host.Data);
        shells = new ShellLocator(host.Install, host.ShellHost);
        updates = new UpdateCheck(host.Data, host.Now);
        log = host.Logs.CreateLogger<SandboxEngine>();
    }

    public DataFolder Data => host.Data;

    public bool IsInstalled => bundle.IsInstalled;

    public IReadOnlyList<string> Install()
    {
        host.PlatformCheck();
        bundle.Install();
        log.LogInformation("installed from {Folder}", host.Install.Folder);
        return [.. shells.All().Where(s => !s.Found).Select(s => $"shell {s.ConfigValue} ({s.FullName}) not found{(s.Note is null ? "" : $" — {s.Note}")}")];
    }

    public string Init(string projectFolder)
    {
        if (!Directory.Exists(projectFolder)) throw new SbxException($"no such folder: {projectFolder}");
        string path = ConfigLoader.Scaffold(projectFolder);
        log.LogInformation("initialized {Config}", path);
        return path;
    }

    public StartPlan PrepareStart(SandboxRef sandbox)
    {
        if (!IsInstalled) Install();   // pending after a failed install hook and after every update (distribution spec, Install step on first use)
        string folder = sandbox.NormalizedFolder;
        if (!Directory.Exists(folder)) throw new StartRefused($"no such folder: {folder}");
        string configPath = sandbox.EffectiveConfigPath;
        if (!File.Exists(configPath))
            throw new StartRefused($"no config file at {configPath} — run `sbx init` or pass `--config <file>`");

        var entry = Refuse(() => profiles.Ensure(sandbox));               // first start: entry + profile before the checks
        var (config, warnings) = Refuse(() => ConfigLoader.Load(sandbox));
        var settings = Refuse(() => UserSettings.Load(host.Data));

        string shellExe = shells.Find(config.Shell)
            ?? throw new StartRefused($"shell {ShellCatalog.ConfigValue(config.Shell)} ({ShellCatalog.FullName(config.Shell)}) not found"
                + (shells.NotFoundNote(config.Shell) is { } note ? $" — {note}" : ""));
        ushort? placeholderPort = config.Network == NetworkPreset.ClaudeApiOnly ? (ushort)1 : null;
        var spec = ContainerSpecBuilder.Build(config, entry.Profile, host.Install, shellExe, placeholderPort);
        if (!spec.IsReadable(shellExe))
            throw new StartRefused($"shell {ShellCatalog.ConfigValue(config.Shell)} ({shellExe}) isn't readable in the sandbox — add a `ro` mount for its folder");

        var environment = EnvironmentBuilder.Resolve(config, log);
        Refuse(() => { host.PlatformCheck(); return 0; });
        Refuse(() => { profiles.EnsureLinks(entry, config.Mounts); return 0; });

        bool another = sessions.Live(entry.Id).Count > 0;
        log.LogInformation("start checks passed for {Folder} ({Id}); {Environment}", folder, entry.Id, environment);
        return new StartPlan(config, entry, environment, another, warnings)
        {
            ShellExecutable = shellExe,
            Command = settings.Command is { } s ? new LaunchCommand(s, LaunchCommandSource.Settings)
                : config.Command is { } c ? new LaunchCommand(c, LaunchCommandSource.Config)
                : null,
        };
    }

    public int RunSession(StartPlan plan, CancellationToken stop)
    {
        SessionLogs.Prune(host.Data, SessionLogs.Keep - 1);
        var entry = plan.Sandbox;
        SessionProxy? proxy = null;
        SessionHandle? handle = null;
        string logPath = SessionLogs.PathFor(host.Data, "pending");
        try
        {
            string sessionKey = Guid.NewGuid().ToString("N")[..12];
            logPath = SessionLogs.PathFor(host.Data, sessionKey);
            using var sessionLogs = LoggerFactory.Create(b => b.AddProvider(new FileLoggerProvider(logPath)));
            var slog = sessionLogs.CreateLogger("Session");
            slog.LogInformation("session for {Folder} ({Id}), config {Config}, shell {Shell}, network {Network}",
                entry.ProjectFolder, entry.Id, plan.Config.ConfigPath, plan.ShellExecutable, NetworkPresets.ConfigValue(plan.Config.Network));

            if (plan.Config.Network == NetworkPreset.ClaudeApiOnly)
                proxy = host.StartProxy(sessionLogs.CreateLogger("Proxy"), stop).GetAwaiter().GetResult();
            ushort? port = proxy?.Port;

            handle = sessions.Register(entry.Id, port);
            profiles.Touch(entry.Id);
            string sessionId = handle.SessionId;
            try
            {
                string sessionFolder = profiles.CreateSessionFolder(entry, sessionId, plan.Config.Mounts);
                foreach (string left in profiles.PruneSessionFolders(entry, id => id == sessionId || sessions.Live(entry.Id).Any(x => x.SessionId == id)))
                    slog.LogWarning("old session folder not fully deleted: {Path}", left);
                var environment = plan.Environment.ForSession(entry.Profile.Root, sessionFolder);

                string claudeConfig = environment.Values.GetValueOrDefault("CLAUDE_CONFIG_DIR") ?? entry.Profile.ClaudeConfig;
                string? claudeSettings = ClaudeSettings.Write(entry.Profile, claudeConfig, w => slog.LogWarning("{Warning}", w));   // cosmetic; never blocks a session
                string? launchCommand = LaunchCommandFor(plan, slog);
                var spec = ContainerSpecBuilder.Build(plan.Config, entry.Profile, host.Install, plan.ShellExecutable, port, claudeSettings is not null,
                    launchCommand);
                string name = SandboxNames.Of(entry.Ref, profiles.All().Select(e => e.Ref));
                var env = EnvironmentBuilder.Build(environment, entry.Profile, spec, plan.Config.Shell, plan.ShellExecutable,
                    host.Install, port, name, claudeSettings, launchCommand, host.LogonEnvironment());
                spec = spec with { Environment = env };
                slog.LogInformation("container: {Ro} ro, {Rw} rw, {Denied} denied, proxy port {Port}; variables {Names}",
                    spec.ReadOnly.Count, spec.ReadWrite.Count, spec.Denied.Count, port?.ToString() ?? "none", string.Join(", ", env.Keys.Order()));

                using var stopSignal = new ManualResetEvent(false);
                using var onCancel = stop.Register(() => stopSignal.Set());
                var onStopEvent = ThreadPool.RegisterWaitForSingleObject(handle.StopRequested, (_, _) => stopSignal.Set(), null, Timeout.Infinite, true);
                try
                {
                    int code = SessionRunner.Run(host.Launcher, spec, ShellCatalog.Attach(plan.Config.Shell), stopSignal,
                        pid => { handle.SetContainerPid(pid); slog.LogInformation("container started, pid {Pid}", pid); }, host.Console);
                    slog.LogInformation("shell exited with {Code}", code);
                    return code;
                }
                finally { onStopEvent.Unregister(null); }
            }
            finally
            {
                // the container is gone by now: SessionRunner.Run returns only after it exits or is killed
                foreach (string left in profiles.DeleteSessionFolder(entry, sessionId))
                    slog.LogWarning("session folder not fully deleted: {Path} — the next start retries", left);
            }
        }
        catch (SbxException e) when (e is not SessionFailed)
        {
            log.LogError(e, "session failed");
            new FileLoggerProvider(logPath).CreateLogger("Session").LogError(e, "session failed");
            throw new SessionFailed($"{e.Message} (log: {logPath})", logPath);
        }
        finally
        {
            handle?.Dispose();
            proxy?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    public StopResult Stop(SandboxRef sandbox)
    {
        var entry = profiles.Find(sandbox);
        if (entry is null) return new StopResult(0, 0);
        var result = sessions.StopAll(entry.Id, StopGrace);
        log.LogInformation("stopped {Folder}: {Stopped} sessions, {Killed} terminated", entry.ProjectFolder, result.Stopped, result.Killed);
        return result;
    }

    public SandboxStatus Status(SandboxRef sandbox)
    {
        var entry = profiles.Find(sandbox);
        var live = entry is null ? [] : sessions.Live(entry.Id);
        return new SandboxStatus(sandbox, entry, StateOf(sandbox.NormalizedFolder, live.Count), entry is null ? 0 : profiles.Size(entry.Id), live);
    }

    public IReadOnlyList<SandboxListing> List()
    {
        var live = sessions.LiveAll().GroupBy(s => s.SandboxId).ToDictionary(g => g.Key, g => g.Count());
        var rows = new List<SandboxListing>();
        foreach (var e in profiles.All())
            rows.Add(new SandboxListing.Sandbox(e.Ref, StateOf(e.ProjectFolder, live.GetValueOrDefault(e.Id)), e.LastStart));
        foreach (string id in profiles.Orphans())
            rows.Add(new SandboxListing.OrphanProfile(id, profiles.Size(id)));
        return rows;
    }

    public RemoveReport Remove(SandboxRef sandbox)
    {
        var entry = profiles.Find(sandbox) ?? throw new SbxException($"no sandbox for {sandbox.NormalizedFolder} ({sandbox.EffectiveConfigPath})");
        return new RemoveReport([RemoveEntry(entry)]);
    }

    public RemoveReport RemoveOrphan(string profileId)
    {
        if (!profiles.Orphans().Contains(profileId)) throw new SbxException($"no orphaned profile {profileId}");
        return new RemoveReport([RemoveProfile(profileId, null)]);
    }

    public RemoveReport RemoveAll()
    {
        var removed = profiles.All().Select(RemoveEntry).ToList();
        removed.AddRange(profiles.Orphans().Select(id => RemoveProfile(id, null)));
        return new RemoveReport(removed);
    }

    public UninstallReport Uninstall()
    {
        var removed = RemoveAll();
        bool dataRemoved = false;
        if (removed.Complete)
        {
            log.LogInformation("uninstalling: deleting {Data}", host.Data.Root);
            dataRemoved = DeleteDataFolder();
        }
        return new UninstallReport(removed, dataRemoved, host.Data.Root, host.Install.Folder) { InstalledBySetup = InstalledBySetup };
    }

    public ConfigDocument OpenConfig(string configPath) => ConfigDocument.Open(configPath);

    public void SaveConfig(ConfigDocument doc) => doc.Save();

    public SettingsDocument OpenSettings() => SettingsDocument.Open(host.Data);

    public void SaveSettings(SettingsDocument doc) => doc.Save();

    public IReadOnlyList<ShellInfo> Shells() => shells.All();

    static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Velopack failing to read its own install turns the update features off; it never fails a command.</summary>
    public bool InstalledBySetup
    {
        get
        {
            try { return host.Releases.IsInstalled; }
            catch (Exception e) { log.LogWarning(e, "can't tell whether Setup installed sbx; update checks off"); return false; }
        }
    }

    bool UpdateChecksOn => InstalledBySetup && host.Variable("SBX_NO_UPDATE_CHECK") != "1";

    public string? UpdateNotice => UpdateChecksOn ? updates.Notice(host.Releases.CurrentVersion) : null;

    public bool UpdateCheckDue => UpdateChecksOn && updates.Due;

    public void CheckForUpdate()
    {
        if (!UpdateChecksOn) return;
        try
        {
            updates.Started();
            updates.Found(host.Releases.Latest(CheckTimeout));
        }
        catch (Exception e) { log.LogWarning(e, "update check failed"); }   // silent: the next due check tries again
    }

    public UpdateResult Update(Action<string, string> starting, Action<int> progress)
    {
        if (!InstalledBySetup) throw new SbxException("this sbx wasn't installed by sbx-win-Setup.exe - update it the way you installed it");
        string current = host.Releases.CurrentVersion ?? "?";
        string? latest = FromSource(() => host.Releases.Latest(TimeSpan.FromSeconds(30)));
        if (latest is null) return new UpdateResult(current, null);
        int running = sessions.LiveAll().Count;
        if (running > 0)
            throw new SbxException($"{running} {(running == 1 ? "session" : "sessions")} running - end them first (sbx stop, or exit the shells)");
        starting(current, latest);
        string downloaded = FromSource(() => host.Releases.Download(progress));
        updates.Found(downloaded);
        log.LogInformation("updating {Current} -> {Latest}", current, downloaded);
        host.Releases.ApplyAfterExit();
        return new UpdateResult(current, downloaded);
    }

    /// <summary>A network or feed failure as a one-line refusal, not an unexpected failure.</summary>
    T FromSource<T>(Func<T> call)
    {
        try { return call(); }
        catch (Exception e) when (e is not SbxException)
        {
            log.LogWarning(e, "release source failed");
            throw new SbxException($"can't reach the release source: {e.Message}");
        }
    }

    public void AfterInstall()
    {
        UserPath.Add(host.UserPath, host.Install.Folder);
        try { Install(); }
        catch (Exception e) { log.LogWarning(e, "install step failed in the install hook; it runs again on first use"); }
    }

    public void BeforeUninstall()
    {
        var u = Uninstall();
        if (!u.DataFolderRemoved) log.LogWarning("uninstall hook: data folder {Data} not fully removed", u.DataFolder);
        UserPath.Remove(host.UserPath, host.Install.Folder);
    }

    RemovedProfile RemoveEntry(SandboxEntry e) => RemoveProfile(e.Id, e.Ref);

    RemovedProfile RemoveProfile(string id, SandboxRef? sandboxRef)
    {
        sessions.StopAll(id, StopGrace);
        long size = profiles.Size(id);
        var report = profiles.Delete(id);
        log.LogInformation("removed profile {Id}: {Bytes} bytes, complete {Complete}", id, size, report.Complete);
        return new RemovedProfile(id, sandboxRef, size, report.Complete, report.Failed);
    }

    bool DeleteDataFolder()
    {
        if (!Directory.Exists(host.Data.Root)) return true;
        var failed = new List<string>();
        foreach (string dir in new[] { host.Data.Sessions, host.Data.Logs, host.Data.Profiles })
            if (Directory.Exists(dir)) TryDeleteTree(dir, failed);
        try { File.Delete(host.Data.InstalledMarker); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed.Add(host.Data.InstalledMarker); }
        TryDeleteTree(host.Data.Root, failed);
        return failed.Count == 0 && !Directory.Exists(host.Data.Root);
    }

    static void TryDeleteTree(string dir, List<string> failed)
    {
        try
        {
            foreach (var child in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                if (child is DirectoryInfo && !child.Attributes.HasFlag(FileAttributes.ReparsePoint)) TryDeleteTree(child.FullName, failed);
                else
                {
                    child.Attributes = FileAttributes.Normal;
                    if (child is DirectoryInfo) Directory.Delete(child.FullName); else child.Delete();
                }
            }
            Directory.Delete(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed.Add(dir); }
    }

    static SandboxState StateOf(string folder, int liveSessions) =>
        liveSessions > 0 ? new SandboxState.Running(liveSessions)
        : !Directory.Exists(folder) ? new SandboxState.FolderMissing()
        : new SandboxState.Stopped();

    /// <summary>Spec, Launch command: only a session with a console runs one — piped input stays the shell's. Logs the source, never the text.</summary>
    string? LaunchCommandFor(StartPlan plan, ILogger slog)
    {
        if (plan.Command is not { } command) return null;
        string source = command.Source == LaunchCommandSource.Settings ? "settings" : "config";
        if (!host.Console.InputIsConsole)
        {
            slog.LogInformation("launch command from {Source} not run: input is not a console", source);
            return null;
        }
        slog.LogInformation("launch command from {Source}", source);
        return command.Text;
    }

    static T Refuse<T>(Func<T> step)
    {
        try { return step(); }
        catch (Exception e) when (e is ConfigException or ProfileException) { throw new StartRefused(e.Message); }
    }
}
