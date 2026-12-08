using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sbx.Engine;

/// <summary>Where the Git bundle came from (architecture, Git bundle): Git for Windows release tag and PortableGit checksum; runtime commit and patches.</summary>
public sealed record BundleProvenance(
    [property: JsonPropertyName("gitForWindowsTag")] string GitForWindowsTag,
    [property: JsonPropertyName("portableGitSha256")] string PortableGitSha256,
    [property: JsonPropertyName("runtimeCommit")] string RuntimeCommit,
    [property: JsonPropertyName("runtimePatches")] IReadOnlyList<string> RuntimePatches)
{
    /// <summary>Reads the provenance file; null when it's missing or unreadable.</summary>
    public static BundleProvenance? Read(InstallLayout install)
    {
        try { return JsonSerializer.Deserialize<BundleProvenance>(File.ReadAllText(install.Provenance)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
