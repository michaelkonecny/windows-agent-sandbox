namespace Sbx.Engine;

/// <summary>A sandbox's state as <c>sbx list</c> shows it.</summary>
public abstract record SandboxState
{
    public sealed record Running(int Sessions) : SandboxState;
    public sealed record Stopped : SandboxState;
    public sealed record FolderMissing : SandboxState;
}
