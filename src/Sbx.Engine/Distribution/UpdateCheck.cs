using System.Text.Json.Nodes;
using Velopack;

namespace Sbx.Engine;

/// <summary>
/// The cached result of the daily update check (distribution spec, Update check): <c>update-check.json</c> in the data
/// folder — last check time, latest version seen. Commands announce from it; a due check refreshes it.
/// </summary>
internal sealed class UpdateCheck(DataFolder data, Func<DateTimeOffset> now)
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(24);

    string FilePath => Path.Combine(data.Root, "update-check.json");

    public bool Due => Read() is not { } c || now() - c.CheckedAt >= Every;

    /// <summary>The notice line when the cached latest is newer than <paramref name="current"/>; otherwise null.</summary>
    public string? Notice(string? current)
    {
        if (current is null || Read()?.Latest is not { } latest) return null;
        if (!SemanticVersion.TryParse(latest, out var l) || !SemanticVersion.TryParse(current, out var c) || l <= c) return null;
        return $"sbx {latest} is available (you have {current}) - run 'sbx update'";
    }

    /// <summary>Stamps the check time before checking (a failing source isn't retried by every command), keeping the latest seen.</summary>
    public void Started() => Write(now(), Read()?.Latest);

    public void Found(string? latest) => Write(now(), latest ?? Read()?.Latest);

    (DateTimeOffset CheckedAt, string? Latest)? Read()
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(FilePath)) is not JsonObject o) return null;
            return (DateTimeOffset.Parse((string)o["checkedAt"]!), (string?)o["latest"]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or System.Text.Json.JsonException
                                      or InvalidOperationException or ArgumentNullException) { return null; }
    }

    void Write(DateTimeOffset checkedAt, string? latest)
    {
        Directory.CreateDirectory(data.Root);
        string tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, new JsonObject { ["checkedAt"] = checkedAt.ToString("O"), ["latest"] = latest }.ToJsonString());
        File.Move(tmp, FilePath, overwrite: true);
    }
}
