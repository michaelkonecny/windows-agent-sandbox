namespace Sbx.Engine;

/// <summary>Paths inside sbx's install folder: sbx.exe and the Git bundle.</summary>
public sealed record InstallLayout(string Folder)
{
    public string SbxExe => Path.Combine(Folder, "sbx.exe");
    public string GitRoot => Path.Combine(Folder, "git");
    public string BashExe => Path.Combine(GitRoot, "usr", "bin", "bash.exe");
    public string PtyBridgeExe => Path.Combine(GitRoot, "usr", "bin", "ptybridge.exe");
    public string PostInstall => Path.Combine(GitRoot, "post-install.bat");
    public string Provenance => Path.Combine(GitRoot, "sbx-bundle.json");

    /// <summary>The layout of the running sbx.exe.</summary>
    public static InstallLayout Current() => new(AppContext.BaseDirectory.TrimEnd('\\'));
}
