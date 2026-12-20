using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sbx.Engine;

/// <summary>Spec, User settings: <c>settings.json</c> in the data folder. <paramref name="Command"/>: null when none.</summary>
public sealed record UserSettings(string? Command)
{
    /// <summary>Missing file → no settings; throws <see cref="ConfigException"/> starting <c>settings file &lt;path&gt;:</c>.</summary>
    public static UserSettings Load(DataFolder data)
    {
        var root = Read(data.Settings);
        if (root is null) return new UserSettings((string?)null);
        if (root["command"] is { } node && (node is not JsonValue v || !v.TryGetValue<string>(out _)))
            throw new ConfigException($"settings file {data.Settings}: `command` must be a string");
        return new UserSettings(ConfigJson.CommandOrNull(ConfigJson.CommandText(root)));
    }

    /// <summary>The file's JSON object, or null when there's no file.</summary>
    internal static JsonObject? Read(string path)
    {
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ConfigException($"settings file {path}: cannot read: {e.Message}");
        }

        JsonNode? node;
        try { node = JsonNode.Parse(text); }
        catch (JsonException e) { throw new ConfigException($"settings file {path}: invalid JSON at {ConfigJson.Position(e)}"); }
        return node as JsonObject ?? throw new ConfigException($"settings file {path}: top level must be a JSON object");
    }
}
