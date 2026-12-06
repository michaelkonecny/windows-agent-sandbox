namespace Sbx.Engine;

/// <summary>Addresses a sandbox: its project folder plus its config file; <paramref name="ConfigPath"/> null = <c>&lt;folder&gt;\.sandbox\config.json</c>.</summary>
public sealed record SandboxRef(string ProjectFolder, string? ConfigPath)
{
    public const string DefaultConfigRelative = @".sandbox\config.json";

    /// <summary>The config file path, absolute and normalized.</summary>
    public string EffectiveConfigPath => Path.GetFullPath(ConfigPath ?? Path.Combine(ProjectFolder, DefaultConfigRelative));

    public string NormalizedFolder => Paths.Normalize(ProjectFolder);

    public static string DefaultConfigPath(string projectFolder) => Path.Combine(Paths.Normalize(projectFolder), DefaultConfigRelative);
}
