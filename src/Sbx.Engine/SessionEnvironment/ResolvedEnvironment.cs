namespace Sbx.Engine;

/// <summary>The config's <c>environment</c> with its sources read. Values live only here and in the container's environment block.</summary>
public sealed class ResolvedEnvironment
{
    internal ResolvedEnvironment(IReadOnlyDictionary<string, string> values) => Values = values;

    internal IReadOnlyDictionary<string, string> Values { get; }

    public IReadOnlyCollection<string> Names => [.. Values.Keys];

    /// <summary>Names only — never values.</summary>
    public override string ToString() => Values.Count == 0 ? "environment: (none)" : "environment: " + string.Join(", ", Values.Keys);
}
