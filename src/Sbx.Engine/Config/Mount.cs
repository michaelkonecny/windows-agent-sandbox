namespace Sbx.Engine;

/// <summary>A resolved mount; <paramref name="ProfileTarget"/> is relative to the sandbox profile (from <c>@profile/&lt;path&gt;</c>).</summary>
public sealed record Mount(string Source, MountMode Mode, string? ProfileTarget);
