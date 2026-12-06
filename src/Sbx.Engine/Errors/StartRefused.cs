namespace Sbx.Engine;

/// <summary>A start check failed; no session was launched.</summary>
public sealed class StartRefused(string message) : SbxException(message);
