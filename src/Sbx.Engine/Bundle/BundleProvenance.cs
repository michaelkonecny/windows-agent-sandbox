using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sbx.Engine;

/// <summary>Where the Git bundle came from (spec, Git bundle): Git for Windows version and checksum, runtime source commit.</summary>
public sealed record BundleProvenance(
    [property: JsonPropertyName("gitForWindowsVersion")] string GitForWindowsVersion,
    [property: JsonPropertyName("portableGitSha256")] string PortableGitSha256,
    [property: JsonPropertyName("runtimeSource")] string RuntimeSource,
    [property: JsonPropertyName("runtimeCommit")] string RuntimeCommit)
{
    /// <summary>Reads the provenance file; null when it's missing or unreadable.</summary>
    public static BundleProvenance? Read(InstallLayout install)
    {
        try { return JsonSerializer.Deserialize<BundleProvenance>(File.ReadAllText(install.Provenance)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
