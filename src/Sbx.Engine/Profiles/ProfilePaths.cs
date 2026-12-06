namespace Sbx.Engine;

/// <summary>A sandbox profile's folders, in the standard Windows profile layout.</summary>
public sealed record ProfilePaths(string Root, string AppData, string LocalAppData, string Temp, string ClaudeConfig)
{
    public static ProfilePaths For(string root)
    {
        string local = Path.Combine(root, "AppData", "Local");
        return new ProfilePaths(root, Path.Combine(root, "AppData", "Roaming"), local, Path.Combine(local, "Temp"), Path.Combine(root, ".claude"));
    }

    /// <summary>Every folder a new profile gets.</summary>
    public IReadOnlyList<string> StandardFolders =>
    [
        Root, AppData, LocalAppData, Temp, ClaudeConfig,
        Path.Combine(Root, "Desktop"), Path.Combine(Root, "Documents"), Path.Combine(Root, "Downloads"),
        Path.Combine(Root, "AppData", "LocalLow"),
    ];
}
