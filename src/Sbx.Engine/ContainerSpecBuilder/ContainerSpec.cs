namespace Sbx.Engine;

/// <summary>sbx's own description of a container — grants, denies, listing, network, command line — free of MXC types.</summary>
public sealed record ContainerSpec(IReadOnlyList<string> ReadOnly, IReadOnlyList<string> ReadWrite,
    IReadOnlyList<string> Denied, IReadOnlyList<string> Enumerate, NetworkSpec Network, string WorkingDirectory,
    string CommandLine, IReadOnlyDictionary<string, string> Environment)
{
    /// <summary>True when the container can read <paramref name="path"/>: under a grant and not under a deny.</summary>
    public bool IsReadable(string path) =>
        ReadOnly.Concat(ReadWrite).Any(g => Paths.IsUnder(path, g)) && !Denied.Any(d => Paths.IsUnder(path, d));
}
