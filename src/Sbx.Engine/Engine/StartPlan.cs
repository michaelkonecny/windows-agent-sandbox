namespace Sbx.Engine;

/// <summary>A start that passed every check; only <see cref="IEngine.PrepareStart"/> makes one.</summary>
public sealed record StartPlan(SandboxConfig Config, SandboxEntry Sandbox, ResolvedEnvironment Environment,
    bool AnotherSessionRunning, IReadOnlyList<string> Warnings)
{
    internal string ShellExecutable { get; init; } = "";
}
