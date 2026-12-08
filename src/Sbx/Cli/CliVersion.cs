using System.Reflection;

namespace Sbx;

/// <summary>The running sbx's version: <c>MAJOR.MINOR.PATCH</c> for a release, <c>MAJOR.MINOR.0-dev</c> otherwise (distribution spec, Versions).</summary>
internal static class CliVersion
{
    public static string Current { get; } =
        typeof(CliVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0-dev";
}
