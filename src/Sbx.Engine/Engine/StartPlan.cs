namespace Sbx.Engine;

/// <summary>A start that passed every check; only <see cref="IEngine.PrepareStart"/> makes one.</summary>
public sealed record StartPlan(SandboxConfig Config, SandboxEntry Sandbox, ResolvedEnvironment Environment,
    bool AnotherSessionRunning, IReadOnlyList<string> Warnings)
{
    internal string ShellExecutable { get; init; } = "";

    /// <summary>Spec, Launch command: the user settings' command over the config's; null when neither has one.</summary>
    public LaunchCommand? Command { get; internal init; }
}
