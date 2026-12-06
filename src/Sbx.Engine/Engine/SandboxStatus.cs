namespace Sbx.Engine;

/// <summary><c>sbx status</c>: the sandbox, its state, profile size and live sessions; <paramref name="Entry"/> null = never started.</summary>
public sealed record SandboxStatus(SandboxRef Ref, SandboxEntry? Entry, SandboxState State, long ProfileSizeBytes,
    IReadOnlyList<SessionInfo> Sessions);
