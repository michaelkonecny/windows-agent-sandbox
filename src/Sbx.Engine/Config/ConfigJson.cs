using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sbx.Engine;

/// <summary>Reads and writes config files as JSON trees; turns parse errors into one-line <see cref="ConfigException"/>s.</summary>
internal static class ConfigJson
{
    static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static JsonObject Read(string path)
    {
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new ConfigException($"no config file at {path} — run `sbx init` or pass `--config <file>`");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ConfigException($"cannot read config {path}: {e.Message}");
        }

        JsonNode? node;
        try { node = JsonNode.Parse(text); }
        catch (JsonException e) { throw new ConfigException($"invalid JSON in {path}: {Position(e)}"); }
        return node as JsonObject ?? throw new ConfigException($"config {path}: top level must be a JSON object");
    }

    public static string Position(JsonException e) =>
        e.LineNumber is { } line ? $"line {line + 1}, column {(e.BytePositionInLine ?? 0) + 1}" : "unknown position";

    public static void Write(string path, JsonObject root)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, root.ToJsonString(WriteOptions) + Environment.NewLine);
    }

    /// <summary>Spec, Launch command: empty or whitespace only means none.</summary>
    public static string? CommandOrNull(string? command) => string.IsNullOrWhiteSpace(command) ? null : command;

    /// <summary>The <c>command</c> key as the TUI edits it: "" when absent or not a string.</summary>
    public static string CommandText(JsonObject root) => root["command"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    /// <summary>Sets the <c>command</c> key; empty removes it.</summary>
    public static void SetCommand(JsonObject root, string command)
    {
        if (command.Length == 0) root.Remove("command");
        else root["command"] = command;
    }

    public static string ModeValue(MountMode mode) => mode == MountMode.ReadWrite ? "rw" : "ro";

    public static bool TryParseMode(string value, out MountMode mode)
    {
        mode = value == "rw" ? MountMode.ReadWrite : MountMode.ReadOnly;
        return value is "rw" or "ro";
    }

    /// <summary>A raw <c>environment</c> value, paths unresolved; null when the shape is invalid.</summary>
    public static EnvValue? ParseEnvValue(JsonNode? node)
    {
        if (node is JsonValue v && v.TryGetValue<string>(out var s)) return new EnvValue.Literal(s);
        if (node is not JsonObject o || o.Count != 1) return null;
        var (key, inner) = o.First();
        if (inner is not JsonValue iv || !iv.TryGetValue<string>(out var arg)) return null;
        return key switch
        {
            "file" => new EnvValue.File(arg),
            "env" => new EnvValue.Env(arg),
            _ => null,
        };
    }

    public static JsonNode EnvValueNode(EnvValue value) => value switch
    {
        EnvValue.Literal l => JsonValue.Create(l.Value),
        EnvValue.File f => new JsonObject { ["file"] = f.Path },
        EnvValue.Env e => new JsonObject { ["env"] = e.Name },
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };
}
