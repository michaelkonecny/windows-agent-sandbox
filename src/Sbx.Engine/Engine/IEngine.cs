namespace Sbx.Engine;

/// <summary>The facade the CLI and TUI call; implemented by <see cref="SandboxEngine"/>, faked in TUI tests.</summary>
public interface IEngine
{
    bool IsInstalled { get; }
    /// <summary>One-time setup; returns warnings (missing shells). Throws <see cref="NotSupportedHost"/>.</summary>
    IReadOnlyList<string> Install();
    /// <summary>Scaffolds the config; returns its path.</summary>
    string Init(string projectFolder);
    /// <summary>Start checks; throws <see cref="StartRefused"/> (or <see cref="NotSupportedHost"/>).</summary>
    StartPlan PrepareStart(SandboxRef sandbox);
    /// <summary>Runs the session on the caller's console; blocks until the shell exits; returns its exit code.</summary>
    int RunSession(StartPlan plan, CancellationToken stop);
    StopResult Stop(SandboxRef sandbox);
    SandboxStatus Status(SandboxRef sandbox);
    /// <summary>History plus orphaned profiles.</summary>
    IReadOnlyList<SandboxListing> List();
    RemoveReport Remove(SandboxRef sandbox);
    RemoveReport RemoveOrphan(string profileId);
    RemoveReport RemoveAll();
    UninstallReport Uninstall();
    ConfigDocument OpenConfig(string configPath);
    void SaveConfig(ConfigDocument doc);
    /// <summary>The user settings file (spec, User settings), for editing; throws <see cref="ConfigException"/>.</summary>
    SettingsDocument OpenSettings();
    void SaveSettings(SettingsDocument doc);
    IReadOnlyList<ShellInfo> Shells();

    /// <summary>Installed by sbx-win-Setup.exe (distribution spec); false for dev builds and the test zip.</summary>
    bool InstalledBySetup { get; }
    /// <summary><c>sbx X is available ...</c> from the cached check, or null (also when checks are off).</summary>
    string? UpdateNotice { get; }
    /// <summary>The daily check is due (and checks are on).</summary>
    bool UpdateCheckDue { get; }
    /// <summary>Runs the update check now and caches its result; never throws.</summary>
    void CheckForUpdate();
    /// <summary><c>sbx update</c>: refuses when not installed by Setup or while sessions run; tells <paramref name="starting"/> (current, new), downloads with percent progress, hands over to Velopack.</summary>
    UpdateResult Update(Action<string, string> starting, Action<int> progress);
    /// <summary>Setup's install hook: user <c>PATH</c> entry, then the install step (failure logged, never thrown).</summary>
    void AfterInstall();
    /// <summary>Uninstall hook: every sandbox and the data folder removed, then the user <c>PATH</c> entry.</summary>
    void BeforeUninstall();
}
