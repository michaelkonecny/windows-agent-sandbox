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
        [.. ShellCatalog.All.Select(k => new ShellInfo(k, ShellCatalog.ConfigValue(k), ShellCatalog.FullName(k), Find(k)))];

    /// <summary>Program Files install (highest version folder), then the Store's app execution alias, then PATH.</summary>
    string? FindPwsh()
    {
        string programFiles = host.Variable("ProgramFiles") ?? @"C:\Program Files";
        var installed = host.Subfolders(Path.Combine(programFiles, "PowerShell"))
            .Select(d => Path.Combine(d, "pwsh.exe"))
            .Where(host.FileExists)
            .OrderByDescending(p => VersionOf(Path.GetFileName(Path.GetDirectoryName(p)!)))
            .FirstOrDefault();
        if (installed is not null) return installed;

        string? localAppData = host.Variable("LOCALAPPDATA");
        if (localAppData is not null)
        {
            string alias = Path.Combine(localAppData, "Microsoft", "WindowsApps", "pwsh.exe");
            if (host.AppExecLinkTarget(alias) is { } target) return target;
        }

        foreach (string dir in (host.Variable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string candidate = Path.Combine(dir, "pwsh.exe");
            if (host.AppExecLinkTarget(candidate) is { } target) return target;
            if (host.FileExists(candidate)) return candidate;
        }
        return null;
    }

    static Version VersionOf(string folderName) =>
        Version.TryParse(folderName.Contains('.') ? folderName : folderName + ".0", out var v) ? v : new Version(0, 0);
}
