namespace Sbx.Engine;

/// <summary>A live session: its session host (the <c>sbx start</c> or TUI process), container and proxy.</summary>
public sealed record SessionInfo(string SessionId, string SandboxId, uint HostPid, DateTimeOffset HostStart,
    uint ContainerPid, ushort? ProxyPort, string StopEvent);
