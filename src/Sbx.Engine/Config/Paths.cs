namespace Sbx.Engine;

/// <summary>Path helpers: absolute, normalized, compared ignoring case (architecture, Units).</summary>
internal static class Paths
{
    public static StringComparer Comparer => StringComparer.OrdinalIgnoreCase;

    /// <summary>Absolute, no trailing separator (except a drive root).</summary>
    public static string Normalize(string path)
    {
        string full = Path.GetFullPath(path);
        return full.Length > 3 ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
    }

    public static bool Equal(string a, string b) => Comparer.Equals(Normalize(a), Normalize(b));

    /// <summary>True when <paramref name="path"/> is <paramref name="root"/> or below it.</summary>
    public static bool IsUnder(string path, string root)
    {
        string p = Normalize(path), r = Normalize(root);
        if (Comparer.Equals(p, r)) return true;
        string prefix = r.EndsWith(Path.DirectorySeparatorChar) ? r : r + Path.DirectorySeparatorChar;
        return p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Resolves a config path: <c>.</c> = project folder, <c>~</c> = host profile, relative = under the project folder.</summary>
    public static string Resolve(string raw, string projectFolder, string homeFolder)
    {
        string s = raw.Replace('/', Path.DirectorySeparatorChar);
        if (s == "~") return Normalize(homeFolder);
        if (s.StartsWith("~" + Path.DirectorySeparatorChar)) return Normalize(Path.Combine(homeFolder, s[2..]));
        return Normalize(Path.IsPathFullyQualified(s) ? s : Path.Combine(projectFolder, s));
    }
}
