using Microsoft.Mxc.Sdk.V1;
using Microsoft.Win32;

namespace Sbx.Engine;

/// <summary>Whether this host can run sbx's containers (spec, Platform requirements).</summary>
public static class ContainerPlatform
{
    /// <summary>Windows 11 build → minimum UBR with MXC's Process Isolation (MXC os-version-support, checked 2026-12-07).</summary>
    public static IReadOnlyDictionary<int, int> MinimumUbr { get; } = new Dictionary<int, int>
    {
        [26100] = 9278,   // 24H2, KB5120998
        [26200] = 9278,   // 25H2, KB5120998
        [26300] = 9550,   // 26H2, KB5124010
        [28000] = 2804,   // 26H1, KB5120996
    };

    public const string Requirement =
        "sbx needs Windows 11 24H2 build 26100.9278+, 25H2 26200.9278+, 26H2 26300.9550+ or 26H1 28000.2804+ with MXC's Process Isolation, not Windows Server";

    /// <summary>Throws <see cref="NotSupportedHost"/> naming the requirement.</summary>
    public static void Check() => Check(MxcSupport, InstallationType, OsBuild);

    internal static void Check(Func<(bool Supported, string? Reason, IReadOnlyList<string> Methods)> support,
        Func<string?> installationType, Func<(int Build, int Ubr)> osBuild)
    {
        if (string.Equals(installationType(), "Server", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedHost($"unsupported host (Windows Server): {Requirement}");
        var (build, ubr) = osBuild();
        if (!MinimumUbr.TryGetValue(build, out int min) || ubr < min)
            throw new NotSupportedHost($"unsupported host (build {build}.{ubr}): {Requirement}");
        (bool supported, string? reason, var methods) = support();
        if (!supported || !methods.Contains("ProcessContainer"))
            throw new NotSupportedHost($"unsupported host (MXC: {(string.IsNullOrWhiteSpace(reason) ? "no ProcessContainer backend" : reason.Trim())}): {Requirement}");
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

    const string CurrentVersionKey = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    static string? InstallationType() => Registry.GetValue(CurrentVersionKey, "InstallationType", null) as string;

    static (int, int) OsBuild() => (Environment.OSVersion.Version.Build, Registry.GetValue(CurrentVersionKey, "UBR", 0) is int ubr ? ubr : 0);
}
