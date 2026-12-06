namespace Sbx.Engine;

/// <summary>The real filesystem.</summary>
internal sealed class DiskFolderView : IFolderView
{
    public static DiskFolderView Instance { get; } = new();

    public IEnumerable<string> Subfolders(string path)
    {
        try { return Directory.EnumerateDirectories(path).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public bool IsJunction(string path)
    {
        try { return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }
}
