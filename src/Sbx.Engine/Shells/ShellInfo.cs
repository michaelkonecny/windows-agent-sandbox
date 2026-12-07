namespace Sbx.Engine;

/// <summary>A shell kind as the frontends show it; <paramref name="Executable"/> null = not found on this machine.</summary>
public sealed record ShellInfo(ShellKind Kind, string ConfigValue, string FullName, string? Executable)
{
    public bool Found => Executable is not null;

    /// <summary>Why it isn't found when that's more than "not installed" (e.g. only the Store install of pwsh).</summary>
    public string? Note { get; init; }
}
