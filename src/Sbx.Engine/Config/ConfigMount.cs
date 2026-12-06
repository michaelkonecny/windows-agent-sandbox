namespace Sbx.Engine;

/// <summary>A mount as written in the config file: paths unresolved, target as typed (e.g. <c>@profile/.ssh</c>).</summary>
public sealed record ConfigMount(string Source, MountMode Mode, string? Target);
