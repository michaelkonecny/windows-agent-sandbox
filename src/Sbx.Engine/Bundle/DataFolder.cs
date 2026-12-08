namespace Sbx.Engine;

/// <summary>sbx's data folder (spec, Data folder): install marker, profiles and entries, session records, logs.</summary>
public sealed record DataFolder(string Root)
{
    public string InstalledMarker => Path.Combine(Root, "installed.json");
    public string Profiles => Path.Combine(Root, "p");
    public string Sessions => Path.Combine(Root, "sessions");
    public string Logs => Path.Combine(Root, "logs");

    /// <summary><c>%LOCALAPPDATA%\sbx</c>, or <c>SBX_DATA</c> when set; throws <see cref="SbxException"/> when that isn't a full path.</summary>
    public static DataFolder Default() => Default(Environment.GetEnvironmentVariable);

    internal static DataFolder Default(Func<string, string?> variable)
    {
        string? overridden = variable("SBX_DATA");
        if (string.IsNullOrEmpty(overridden))
            return new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sbx"));
        if (!Path.IsPathFullyQualified(overridden)) throw new SbxException($"SBX_DATA must be a full path: {overridden}");
        return new(overridden);
    }
}
