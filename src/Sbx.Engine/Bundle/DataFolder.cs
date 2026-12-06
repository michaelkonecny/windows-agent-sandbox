namespace Sbx.Engine;

/// <summary>sbx's data folder (<c>%LOCALAPPDATA%\sbx</c>): install marker, profiles and entries, session records, logs.</summary>
public sealed record DataFolder(string Root)
{
    public string InstalledMarker => Path.Combine(Root, "installed.json");
    public string Profiles => Path.Combine(Root, "p");
    public string Sessions => Path.Combine(Root, "sessions");
    public string Logs => Path.Combine(Root, "logs");

    public static DataFolder Default() =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sbx"));
}
