namespace Sbx.Engine;

/// <summary>Same alias and same relative path, case ignored — as Windows compares paths.</summary>
sealed class AliasPathComparer : IEqualityComparer<AliasPath>
{
    public bool Equals(AliasPath? x, AliasPath? y) =>
        x is not null && y is not null && x.Alias == y.Alias && Paths.Comparer.Equals(x.Relative, y.Relative);

    public int GetHashCode(AliasPath p) => HashCode.Combine(p.Alias, Paths.Comparer.GetHashCode(p.Relative));
}
