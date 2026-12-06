namespace Sbx.Engine;

/// <summary>Sessions stopped, and how many of their hosts had to be terminated after the grace period.</summary>
public sealed record StopResult(int Stopped, int Killed);
