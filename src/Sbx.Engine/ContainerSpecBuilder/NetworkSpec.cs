namespace Sbx.Engine;

/// <summary>A container's network: nothing, only its proxy's loopback port, or everything.</summary>
public abstract record NetworkSpec
{
    public sealed record None : NetworkSpec;
    public sealed record ViaProxy(ushort Port) : NetworkSpec;
    public sealed record All : NetworkSpec;
}
