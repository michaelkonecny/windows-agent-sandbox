namespace Sbx.Engine;

/// <summary>
/// The config's <c>environment</c> with its sources read. Values live only here and in the container's environment block. Alias values
/// (spec, Environment variables) stay unexpanded until <see cref="ForSession"/> names the session folder.
/// </summary>
public sealed class ResolvedEnvironment
{
    internal ResolvedEnvironment(IReadOnlyDictionary<string, string> values, IReadOnlyList<Workaround>? workarounds = null,
        IReadOnlyDictionary<string, AliasPath>? aliases = null)
    {
        Values = values;
        Workarounds = workarounds ?? [];
        Aliases = aliases ?? new Dictionary<string, AliasPath>();
    }

    internal IReadOnlyDictionary<string, string> Values { get; }

    /// <summary>Variables whose value is a sandbox alias, not yet expanded.</summary>
    internal IReadOnlyDictionary<string, AliasPath> Aliases { get; }

    /// <summary>The config's workarounds; those that set session variables apply in <see cref="EnvironmentBuilder.Build"/>.</summary>
    internal IReadOnlyList<Workaround> Workarounds { get; }

    public IReadOnlyCollection<string> Names => [.. Values.Keys, .. Aliases.Keys];

    /// <summary>The same environment with every alias value expanded to its full path.</summary>
    internal ResolvedEnvironment ForSession(string profileRoot, string sessionFolder)
    {
        var values = new Dictionary<string, string>(Values, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, alias) in Aliases) values[name] = alias.Resolve(profileRoot, sessionFolder);
        return new ResolvedEnvironment(values, Workarounds);
    }

    /// <summary>Names only — never values.</summary>
    public override string ToString() => Names.Count == 0 ? "environment: (none)" : "environment: " + string.Join(", ", Names);
}
