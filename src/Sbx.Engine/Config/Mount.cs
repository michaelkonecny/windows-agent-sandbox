namespace Sbx.Engine;

/// <summary>A resolved mount; <paramref name="Target"/> is where it also appears in the sandbox (from <c>@profile/&lt;path&gt;</c> or <c>@session/&lt;path&gt;</c>).</summary>
public sealed record Mount(string Source, MountMode Mode, AliasPath? Target);
