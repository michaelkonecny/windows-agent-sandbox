namespace Sbx.Engine;

/// <summary>What <c>sbx uninstall</c> removed, and the install folder for the user to delete.</summary>
public sealed record UninstallReport(RemoveReport Removed, bool DataFolderRemoved, string DataFolder, string InstallFolder);
