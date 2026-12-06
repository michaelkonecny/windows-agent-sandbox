namespace Sbx.Engine;

/// <summary>The real host for shell lookup: disk, app execution aliases, this process's environment.</summary>
internal sealed class DiskShellHost : IShellHost
{
    public static DiskShellHost Instance { get; } = new();

    public bool FileExists(string path) => File.Exists(path);

    public IEnumerable<string> Subfolders(string path) => DiskFolderView.Instance.Subfolders(path);

    public string? AppExecLinkTarget(string path) => ReparsePoints.AppExecLinkTarget(path);

    public string? Variable(string name) => Environment.GetEnvironmentVariable(name);
}
