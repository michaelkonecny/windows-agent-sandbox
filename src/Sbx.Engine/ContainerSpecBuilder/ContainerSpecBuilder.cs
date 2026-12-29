namespace Sbx.Engine;

/// <summary>Turns a resolved config into a container spec (spec, Filesystem isolation; spec, Container request).</summary>
public static class ContainerSpecBuilder
{
    public const string ContainerInitVerb = "_container-init";

    /// <summary>Read-only defaults: the trees Windows' own ACLs open to every AppContainer.</summary>
    public static IReadOnlyList<string> DefaultReadOnlyTrees { get; } =
    [
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
    ];

    static string ProgramData => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    /// <summary>
    /// Builds the spec without environment; Engine adds it once <see cref="ContainerSpec.IsReadable"/> has filtered PATH.
    /// <paramref name="claudeSettings"/>, <paramref name="launchCommand"/>: see <see cref="ShellCatalog.CommandLine"/>.
    /// </summary>
    public static ContainerSpec Build(SandboxConfig c, ProfilePaths p, InstallLayout install, string shellExecutable, ushort? proxyPort,
        bool claudeSettings = false, string? launchCommand = null) =>
        Build(c, p, install, shellExecutable, proxyPort, DiskFolderView.Instance, File.Exists, Directory.Exists, claudeSettings, launchCommand);

    internal static ContainerSpec Build(SandboxConfig c, ProfilePaths p, InstallLayout install, string shellExecutable,
        ushort? proxyPort, IFolderView view, Func<string, bool> isFile, Func<string, bool> isDirectory, bool claudeSettings = false,
        string? launchCommand = null)
    {
        var readWrite = new List<string>();
        var readOnly = new List<string>();
        foreach (var m in c.Mounts)
        {
            if (m.Target is not null && isFile(m.Source)) continue;   // hardlinked into the profile or session folder: no grant of its own
            (m.Mode == MountMode.ReadWrite ? readWrite : readOnly).Add(m.Source);
        }
        readWrite.Add(p.Root);
        string configFolder = Path.Combine(c.ProjectFolder, ".sbx");
        if (isDirectory(configFolder)) readOnly.Add(configFolder);   // MXC refuses grants on paths that don't exist
        readOnly.AddRange(DefaultReadOnlyTrees);
        readOnly.Add(install.Folder);

        var grants = readOnly.Concat(readWrite).ToList();
        var denied = ListingDenies.Compute(grants, [.. DefaultReadOnlyTrees, ProgramData], view);

        NetworkSpec network = c.Network switch
        {
            NetworkPreset.None => new NetworkSpec.None(),
            NetworkPreset.ClaudeApiOnly => new NetworkSpec.ViaProxy(proxyPort ?? throw new ArgumentException("a proxied preset needs a proxy port", nameof(proxyPort))),
            NetworkPreset.All => new NetworkSpec.All(),
            _ => throw new ArgumentOutOfRangeException(nameof(c)),
        };

        string shellCommandLine = ShellCatalog.CommandLine(c.Shell, shellExecutable, install, claudeSettings, launchCommand,
            claudeLauncher: c.Workarounds.Contains(Workaround.ClaudeVoice));
        string commandLine = $"\"{install.SbxExe}\" {ContainerInitVerb} -- {shellCommandLine}";

        return new ContainerSpec(readOnly, readWrite, denied, [Path.GetPathRoot(Environment.SystemDirectory)!],
            network, c.ProjectFolder, commandLine, new Dictionary<string, string>());
    }
}
