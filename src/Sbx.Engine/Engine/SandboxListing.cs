namespace Sbx.Engine;

/// <summary>One row of the history: a sandbox, or a profile folder no entry names (orphan).</summary>
public abstract record SandboxListing
{
    public sealed record Sandbox(SandboxRef Ref, SandboxState State, DateTimeOffset? LastStart) : SandboxListing;
    public sealed record OrphanProfile(string ProfileId, long SizeBytes) : SandboxListing;
}
