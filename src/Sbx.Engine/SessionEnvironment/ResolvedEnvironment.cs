namespace Sbx.Engine;

/// <summary>The config's <c>environment</c> with its sources read. Values live only here and in the container's environment block.</summary>
public sealed class ResolvedEnvironment
{
    internal ResolvedEnvironment(IReadOnlyDictionary<string, string> values, IReadOnlyList<Workaround>? workarounds = null)
    {
        Values = values;
        Workarounds = workarounds ?? [];
    }

    internal IReadOnlyDictionary<string, string> Values { get; }

    /// <summary>The config's workarounds; those that set session variables apply in <see cref="EnvironmentBuilder.Build"/>.</summary>
    internal IReadOnlyList<Workaround> Workarounds { get; }

    public IReadOnlyCollection<string> Names => [.. Values.Keys];

    /// <summary>Names only — never values.</summary>
    public override string ToString() => Values.Count == 0 ? "environment: (none)" : "environment: " + string.Join(", ", Values.Keys);
}
