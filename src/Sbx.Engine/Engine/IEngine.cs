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
    IReadOnlyList<ShellInfo> Shells();
}
