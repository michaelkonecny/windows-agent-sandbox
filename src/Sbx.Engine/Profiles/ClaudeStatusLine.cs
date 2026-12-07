using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sbx.Engine;

/// <summary>Puts the sandbox tag in front of Claude Code's status line, in the profile's Claude <c>settings.json</c> (spec, Claude Code status line).</summary>
internal static class ClaudeStatusLine
{
    /// <summary>Run by Claude Code through bash; reads the name at run time, so it's never parsed as shell code.</summary>
    public const string TagCommand = "printf '(sbx:%s) ' \"$SBX_SANDBOX\"";

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, IndentSize = 2 };

    /// <summary>Returns null when the file is tagged (now or already), else a warning saying why it was left untouched.</summary>
    public static string? Ensure(ProfilePaths profile)
    {
        string path = Path.Combine(profile.ClaudeConfig, "settings.json");
        if (LinkOnTheWay(profile.Root, path) is { } link) return $"Claude status line not tagged: {link} is a link";

        JsonObject settings;
        if (File.Exists(path))
        {
            try { settings = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new JsonException("not an object"); }
            catch (JsonException e) { return $"Claude status line not tagged: {path} doesn't parse ({e.Message})"; }
        }
        else settings = [];

        switch (settings["statusLine"])
        {
            case null:
                settings["statusLine"] = new JsonObject { ["type"] = "command", ["command"] = TagCommand };
                break;
            case JsonObject line when line["command"] is JsonValue v && v.TryGetValue(out string? command):
                if (command.StartsWith(TagCommand, StringComparison.Ordinal)) return null;
                line["command"] = $"{TagCommand}; {command}";
                break;
            default:
                return $"Claude status line not tagged: statusLine in {path} has no string command";
        }

        Directory.CreateDirectory(profile.ClaudeConfig);
        string temp = path + ".sbx-tmp";
        File.WriteAllText(temp, settings.ToJsonString(Indented) + "\n");
        File.Move(temp, path, overwrite: true);
        return null;
    }

    /// <summary>The first link among the folders from <paramref name="root"/> down to the file, and the file itself (also a hardlink); null if none.</summary>
    static string? LinkOnTheWay(string root, string file)
    {
        for (string? dir = Path.GetDirectoryName(file); dir is not null && Paths.IsUnder(dir, root) && !Paths.Equal(dir, root); dir = Path.GetDirectoryName(dir))
            if (Directory.Exists(dir) && File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint)) return dir;
        if (!File.Exists(file)) return null;
        return File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint) || FileLinks.LinkCount(file) > 1 ? file : null;
    }
}
