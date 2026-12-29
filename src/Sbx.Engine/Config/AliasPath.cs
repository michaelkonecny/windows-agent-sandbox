namespace Sbx.Engine;

/// <summary>A path under a sandbox alias: <c>@session/a/b</c> → (Session, <c>a\b</c>). <paramref name="Relative"/> is empty for the alias's root.</summary>
public sealed record AliasPath(SandboxAlias Alias, string Relative)
{
    public static AliasPath InProfile(string relative) => new(SandboxAlias.Profile, relative);

    public static AliasPath InSession(string relative) => new(SandboxAlias.Session, relative);

    public static string NameOf(SandboxAlias alias) => alias == SandboxAlias.Profile ? "@profile" : "@session";

    /// <summary>True when <paramref name="text"/> starts with <c>@profile/</c> or <c>@session/</c>.</summary>
    public static bool HasPrefix(string text) => Enum.GetValues<SandboxAlias>().Any(a => text.StartsWith(NameOf(a) + "/", StringComparison.Ordinal));

    /// <summary>
    /// Null when <paramref name="text"/> is neither an alias prefix (<c>@session/…</c>) nor, with <paramref name="rootAllowed"/>, a bare
    /// alias (<c>@session</c>). Throws <see cref="FormatException"/> with the reason when it names one but not a path inside it.
    /// </summary>
    public static AliasPath? Parse(string text, bool rootAllowed)
    {
        foreach (var alias in Enum.GetValues<SandboxAlias>())
        {
            string name = NameOf(alias);
            if (rootAllowed && text == name) return new AliasPath(alias, "");
            if (!text.StartsWith(name + "/", StringComparison.Ordinal)) continue;

            string rest = text[(name.Length + 1)..];
            var parts = rest.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            string inside = alias == SandboxAlias.Profile ? "the profile" : "the session folder";
            if (parts.Contains("..")) throw new FormatException("must not contain `..`");
            if (Path.IsPathRooted(rest) || parts.Any(p => p == "." || p.Contains(':')) || (parts.Length == 0 && !rootAllowed))
                throw new FormatException($"must name a path inside {inside}");
            return new AliasPath(alias, string.Join(Path.DirectorySeparatorChar, parts));
        }
        return null;
    }

    /// <summary>The full path, given the folders the aliases stand for.</summary>
    public string Resolve(string profileRoot, string sessionFolder)
    {
        string root = Alias == SandboxAlias.Profile ? profileRoot : sessionFolder;
        return Relative.Length == 0 ? root : Path.Combine(root, Relative);
    }

    public override string ToString() => Relative.Length == 0 ? NameOf(Alias) : $"{NameOf(Alias)}/{Relative.Replace('\\', '/')}";
}
