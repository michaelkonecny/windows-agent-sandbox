namespace Sbx.Engine;

/// <summary>Fixed facts per shell kind: names, container command line, attach mode, folders, variables.</summary>
internal static class ShellCatalog
{
    public static IReadOnlyList<ShellKind> All { get; } = Enum.GetValues<ShellKind>();

    public static string ConfigValue(ShellKind kind) => kind switch
    {
        ShellKind.GitBash => "git-bash",
        ShellKind.Cmd => "cmd",
        ShellKind.PowerShell => "powershell",
        ShellKind.Pwsh => "pwsh",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static string FullName(ShellKind kind) => kind switch
    {
        ShellKind.GitBash => "Git Bash",
        ShellKind.Cmd => "Command Prompt",
        ShellKind.PowerShell => "PowerShell 5.1",
        ShellKind.Pwsh => "PowerShell 7+",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static bool TryParse(string value, out ShellKind kind)
    {
        foreach (var k in All)
            if (ConfigValue(k) == value) { kind = k; return true; }
        kind = default;
        return false;
    }

    public static AttachMode Attach(ShellKind kind) => kind == ShellKind.GitBash ? AttachMode.VtRelay : AttachMode.Inherit;

    /// <summary>The command line the container init starts; <paramref name="executable"/> as found by <see cref="ShellLocator"/>.</summary>
    public static string CommandLine(ShellKind kind, string executable, InstallLayout install) => kind == ShellKind.GitBash
        ? $"{Quote(install.PtyBridgeExe)} {Quote(executable)} --login"
        : Quote(executable);

    /// <summary>Folders appended to the session's PATH.</summary>
    public static IReadOnlyList<string> Folders(ShellKind kind, string executable, InstallLayout install) => kind == ShellKind.GitBash
        ? [Path.Combine(install.GitRoot, "cmd"), Path.Combine(install.GitRoot, "mingw64", "bin"), Path.Combine(install.GitRoot, "usr", "bin")]
        : [Path.GetDirectoryName(executable)!];

    /// <summary>Shell-specific session variables.</summary>
    public static IReadOnlyDictionary<string, string> Variables(ShellKind kind) => kind == ShellKind.GitBash
        ? new Dictionary<string, string> { ["CHERE_INVOKING"] = "1" }
        : new Dictionary<string, string>();

    static string Quote(string path) => $"\"{path}\"";
}
