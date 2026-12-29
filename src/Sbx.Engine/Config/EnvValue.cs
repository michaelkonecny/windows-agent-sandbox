namespace Sbx.Engine;

/// <summary>An <c>environment</c> value: a literal string or a host-side source.</summary>
public abstract record EnvValue
{
    public sealed record Literal(string Value) : EnvValue;
    public sealed record File(string Path) : EnvValue;
    public sealed record Env(string Name) : EnvValue;

    /// <summary>A string naming a sandbox alias (spec, Environment variables); expanded per session.</summary>
    public sealed record Alias(AliasPath Path) : EnvValue;
}
