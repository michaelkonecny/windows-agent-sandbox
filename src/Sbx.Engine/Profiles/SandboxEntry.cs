namespace Sbx.Engine;

/// <summary>A sandbox in the history: its entry file plus its profile folder.</summary>
public sealed record SandboxEntry(string Id, string ProjectFolder, string ConfigPath, DateTimeOffset? LastStart, ProfilePaths Profile)
{
    public SandboxRef Ref => new(ProjectFolder, Paths.Equal(ConfigPath, SandboxRef.DefaultConfigPath(ProjectFolder)) ? null : ConfigPath);
}
