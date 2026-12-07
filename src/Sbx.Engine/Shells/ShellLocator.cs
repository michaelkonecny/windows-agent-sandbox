namespace Sbx.Engine;

/// <summary>Finds each shell's executable on the host.</summary>
internal sealed class ShellLocator(InstallLayout install, IShellHost host)
{
    public string? Find(ShellKind kind)
    {
        string system32 = Path.Combine(host.Variable("SystemRoot") ?? @"C:\Windows", "System32");
        string? path = kind switch
        {
            ShellKind.GitBash => install.BashExe,
            ShellKind.Cmd => Path.Combine(system32, "cmd.exe"),
            ShellKind.PowerShell => Path.Combine(system32, "WindowsPowerShell", "v1.0", "powershell.exe"),
            ShellKind.Pwsh => FindPwsh(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        return path is not null && host.FileExists(path) ? path : null;
    }

    public IReadOnlyList<ShellInfo> All() =>
        [.. ShellCatalog.All.Select(k => new ShellInfo(k, ShellCatalog.ConfigValue(k), ShellCatalog.FullName(k), Find(k)) { Note = NotFoundNote(k) })];

    /// <summary>
    /// Program Files install (highest version folder), then PATH. The Microsoft Store install (app execution alias, or a
    /// path under WindowsApps) is skipped: no process in a container may start it (spec, Shell).
    /// </summary>
    string? FindPwsh()
    {
        string programFiles = host.Variable("ProgramFiles") ?? @"C:\Program Files";
        var installed = host.Subfolders(Path.Combine(programFiles, "PowerShell"))
            .Select(d => Path.Combine(d, "pwsh.exe"))
            .Where(host.FileExists)
            .OrderByDescending(p => VersionOf(Path.GetFileName(Path.GetDirectoryName(p)!)))
            .FirstOrDefault();
        if (installed is not null) return installed;

        foreach (string dir in (host.Variable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string candidate = Path.Combine(dir, "pwsh.exe");
            if (IsStore(candidate)) continue;
            if (host.FileExists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>True when only the Microsoft Store pwsh is installed — found, but unusable in a sandbox.</summary>
    public bool OnlyStorePwsh() => FindPwsh() is null && StoreAlias() is not null;

    /// <summary>Why a shell counts as not found, beyond "not installed"; null otherwise.</summary>
    public string? NotFoundNote(ShellKind kind) => kind == ShellKind.Pwsh && OnlyStorePwsh()
        ? "the Microsoft Store install can't run in a sandbox; install PowerShell 7 from the MSI"
        : null;

    string? StoreAlias()
    {
        string? localAppData = host.Variable("LOCALAPPDATA");
        return localAppData is null ? null : host.AppExecLinkTarget(Path.Combine(localAppData, "Microsoft", "WindowsApps", "pwsh.exe"));
    }

    bool IsStore(string path) =>
        host.AppExecLinkTarget(path) is not null || path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);

    static Version VersionOf(string folderName) =>
        Version.TryParse(folderName.Contains('.') ? folderName : folderName + ".0", out var v) ? v : new Version(0, 0);
}
