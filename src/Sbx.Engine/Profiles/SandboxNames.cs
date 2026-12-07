namespace Sbx.Engine;

/// <summary>Sandbox names (spec, Sandbox name): folder name; the path when another folder has the same name; plus the config file's name when several sandboxes share the folder.</summary>
public static class SandboxNames
{
    /// <summary>The name of each sandbox in <paramref name="sandboxes"/>, judged against the others.</summary>
    public static Dictionary<SandboxRef, string> For(IEnumerable<SandboxRef> sandboxes)
    {
        var list = sandboxes.ToList();
        return list.Distinct().ToDictionary(r => r, r => Name(r, list));
    }

    /// <summary>The name of <paramref name="sandbox"/> among <paramref name="others"/>, which may hold it already.</summary>
    public static string Of(SandboxRef sandbox, IEnumerable<SandboxRef> others) =>
        Name(sandbox, [.. others.Where(o => !Same(o, sandbox)), sandbox]);

    static string Name(SandboxRef r, IReadOnlyList<SandboxRef> all)
    {
        string folder = r.NormalizedFolder;
        string leaf = Leaf(folder);
        bool nameShared = all.Any(o => !Paths.Equal(o.ProjectFolder, r.ProjectFolder) && Paths.Comparer.Equals(Leaf(o.NormalizedFolder), leaf));
        bool folderShared = all.Count(o => Paths.Equal(o.ProjectFolder, r.ProjectFolder)) > 1;
        string name = nameShared ? folder : leaf;
        return folderShared ? $"{name} ({Path.GetFileName(r.EffectiveConfigPath)})" : name;
    }

    static bool Same(SandboxRef a, SandboxRef b) =>
        Paths.Equal(a.ProjectFolder, b.ProjectFolder) && Paths.Equal(a.EffectiveConfigPath, b.EffectiveConfigPath);

    static string Leaf(string folder) => Path.GetFileName(folder.TrimEnd('\\')) is { Length: > 0 } l ? l : folder;
}
