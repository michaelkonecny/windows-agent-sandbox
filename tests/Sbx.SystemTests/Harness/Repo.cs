namespace Sbx.SystemTests;

/// <summary>Finds the repository and the newest package zip in its artifacts folder.</summary>
internal static class Repo
{
    public static string? Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "sbx.slnx"))) return d.FullName;
        return null;
    }

    public static string? NewestZip()
    {
        string? root = Root();
        if (root is null || !Directory.Exists(Path.Combine(root, "artifacts"))) return null;
        return new DirectoryInfo(Path.Combine(root, "artifacts")).EnumerateFiles("sbx-*.zip")
            .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName;
    }
}
