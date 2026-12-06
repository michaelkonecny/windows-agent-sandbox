using Sbx.Engine;

namespace Sbx.Engine.Tests;

/// <summary>Skips [mxc] tests on hosts that can't run containers, naming the requirement.</summary>
internal static class MxcHost
{
    static readonly Lazy<string?> Unsupported = new(() =>
    {
        try { ContainerPlatform.Check(); return null; }
        catch (NotSupportedHost e) { return e.Message; }
    });

    public static void SkipUnlessSupported()
    {
        if (Unsupported.Value is { } why) Assert.Skip($"[mxc] {why}");
    }
}
