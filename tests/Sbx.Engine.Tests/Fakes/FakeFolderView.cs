using Sbx.Engine;

namespace Sbx.Engine.Tests;

/// <summary>A folder tree in memory: every ancestor of an added folder exists too.</summary>
internal sealed class FakeFolderView : IFolderView
{
    readonly HashSet<string> folders = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> junctions = new(StringComparer.OrdinalIgnoreCase);

    public FakeFolderView(params string[] paths)
    {
        foreach (string p in paths) Add(p);
    }

    public void Add(string path, bool junction = false)
    {
        if (junction) junctions.Add(path);
        for (string? p = path; p is not null; p = Path.GetDirectoryName(p)) folders.Add(p);
    }

    public IEnumerable<string> Subfolders(string path) =>
        folders.Where(f => string.Equals(Path.GetDirectoryName(f), path, StringComparison.OrdinalIgnoreCase));

    public bool IsJunction(string path) => junctions.Contains(path);
}
