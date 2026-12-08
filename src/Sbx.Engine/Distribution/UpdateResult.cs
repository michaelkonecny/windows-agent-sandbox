namespace Sbx.Engine;

/// <summary>What <c>sbx update</c> did: <see cref="Installed"/> null = already the newest; otherwise the version Velopack swaps in after exit.</summary>
public sealed record UpdateResult(string Current, string? Installed);
