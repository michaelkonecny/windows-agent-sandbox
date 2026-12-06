namespace Sbx.Engine;

/// <summary>A shell kind as the frontends show it; <paramref name="Executable"/> null = not found on this machine.</summary>
public sealed record ShellInfo(ShellKind Kind, string ConfigValue, string FullName, string? Executable)
{
    public bool Found => Executable is not null;
}
