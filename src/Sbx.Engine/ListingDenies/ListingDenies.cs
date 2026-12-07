namespace Sbx.Engine;

/// <summary>Computes the sibling denies that narrow folder listing (spec, Container request).</summary>
internal static class ListingDenies
{
    /// <summary>
    /// Every subfolder of each ancestor of a grant that isn't itself an ancestor or a grant (or above one).
    /// Ancestors inside another grant (the project folder above <c>.sandbox</c>) deny nothing.
    /// Skips junctions (denying one denies its target), and the trees in <paramref name="skipTrees"/> with
    /// everything inside them (read-only defaults, <c>C:\ProgramData</c>).
    /// </summary>
    public static IReadOnlyList<string> Compute(IEnumerable<string> grants, IEnumerable<string> skipTrees, IFolderView view)
    {
        var needed = grants.Select(Paths.Normalize).Distinct(Paths.Comparer).ToList();
        var skip = skipTrees.Select(Paths.Normalize).ToList();
        var ancestors = needed.SelectMany(Ancestors).Distinct(Paths.Comparer)
            .Where(a => !needed.Any(n => Paths.IsUnder(a, n)))   // inside a grant: its contents stay reachable
            .OrderBy(a => a.Length).ToList();
        var chain = new HashSet<string>(ancestors.Concat(needed), Paths.Comparer);

        var denies = new List<string>();
        var seen = new HashSet<string>(Paths.Comparer);
        foreach (string ancestor in ancestors)
        {
            if (skip.Any(s => Paths.IsUnder(ancestor, s))) continue;
            foreach (string child in view.Subfolders(ancestor))
            {
                if (chain.Contains(child) || skip.Any(s => Paths.IsUnder(child, s))) continue;
                if (needed.Any(n => Paths.IsUnder(n, child))) continue;
                if (view.IsJunction(child)) continue;
                if (seen.Add(child)) denies.Add(child);
            }
        }
        return denies;
    }

    static IEnumerable<string> Ancestors(string path)
    {
        for (string? p = Path.GetDirectoryName(path); p is not null; p = Path.GetDirectoryName(p))
            yield return p;
    }
}
