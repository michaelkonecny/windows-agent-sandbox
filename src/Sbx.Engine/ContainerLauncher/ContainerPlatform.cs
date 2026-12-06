using Microsoft.Mxc.Sdk.V1;
using Microsoft.Win32;

namespace Sbx.Engine;

/// <summary>Whether this host can run sbx's containers (spec, Platform requirements).</summary>
public static class ContainerPlatform
{
    public const string Requirement =
        "sbx needs Windows 11 24H2 build 26100.9278+, 25H2 26200.9278+ or 26H1 28000.2804+ with native PSEC (MXC ProcessContainer), not Windows Server";

    /// <summary>Throws <see cref="NotSupportedHost"/> naming the requirement.</summary>
    public static void Check() => Check(MxcSupport, InstallationType);

    internal static void Check(Func<(bool Supported, string? Reason, IReadOnlyList<string> Methods)> support, Func<string?> installationType)
    {
        if (string.Equals(installationType(), "Server", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedHost($"unsupported host: {Requirement}");
        (bool supported, string? reason, var methods) = support();
        if (!supported || !methods.Contains("ProcessContainer"))
            throw new NotSupportedHost($"unsupported host: {Requirement}{(string.IsNullOrWhiteSpace(reason) ? "" : $" ({reason.Trim()})")}");
    }

    static (bool, string?, IReadOnlyList<string>) MxcSupport()
    {
        try
        {
            var s = MxcPlatform.GetPlatformSupport();
            return (s.IsSupported, s.Reason, s.AvailableMethods?.Select(m => m.ToString()).ToList() ?? []);
        }
        catch (Exception e) when (e is MxcException or DllNotFoundException or EntryPointNotFoundException)
        {
            return (false, e.Message, []);
        }
    }

    static string? InstallationType() =>
        Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallationType", null) as string;
}
