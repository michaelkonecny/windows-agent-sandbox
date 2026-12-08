namespace Sbx.Engine;

/// <summary>What <c>sbx uninstall</c> removed, and where sbx itself is: Setup's install (removed from Settings → Apps) or a folder to delete.</summary>
public sealed record UninstallReport(RemoveReport Removed, bool DataFolderRemoved, string DataFolder, string InstallFolder)
{
    public bool InstalledBySetup { get; init; }
}
