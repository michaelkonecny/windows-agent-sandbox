namespace Sbx.Engine;

/// <summary>A parsed, validated config; every path absolute.</summary>
public sealed record SandboxConfig(string ProjectFolder, string ConfigPath, IReadOnlyList<Mount> Mounts,
    ShellKind Shell, NetworkPreset Network, IReadOnlyDictionary<string, EnvValue> Environment)
{
    /// <summary>Spec, Workarounds. Empty unless the config lists one.</summary>
    public IReadOnlyList<Workaround> Workarounds { get; init; } = [];

    /// <summary>Spec, Launch command. Null when absent, empty or whitespace only.</summary>
    public string? Command { get; init; }
}
