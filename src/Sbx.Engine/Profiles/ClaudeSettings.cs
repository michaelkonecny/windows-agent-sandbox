using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sbx.Engine;

/// <summary>
/// The settings file each shell's <c>claude</c> passes with <c>--settings</c>: the user's own status line with the sandbox tag
/// at its end (spec, Claude Code status line). Claude Code's own <c>settings.json</c> is only read — it may be a host file.
/// </summary>
internal static class ClaudeSettings
{
    /// <summary>Run by Claude Code through bash; reads the name at run time, so it's never parsed as shell code.</summary>
    public const string TagCommand = "printf '[sbx:%s]' \"$SBX_SANDBOX\"";

    /// <summary>The tag an sbx before the <c>[sbx:…]</c> format wrote into the user's own <c>settings.json</c>, in front of their command.</summary>
    const string OldTagCommand = "printf '(sbx:%s) ' \"$SBX_SANDBOX\"";

    /// <summary>
    /// The user's command, then the tag, on its last line: <c>$( )</c> drops trailing line breaks, and the line breaks around
    /// the command keep a trailing <c>#</c> comment in it from swallowing the <c>)</c>.
    /// </summary>
    static string Wrap(string command) => $"printf '%s [sbx:%s]' \"$(\n{command}\n)\" \"$SBX_SANDBOX\"";

    /// <summary>The command without an old tag and the <c>;</c> after it; empty when nothing else is left.</summary>
    static string WithoutOldTag(string command)
    {
        if (!command.StartsWith(OldTagCommand, StringComparison.Ordinal)) return command;
        string rest = command[OldTagCommand.Length..].TrimStart();
        return (rest.StartsWith(';') ? rest[1..] : rest).Trim();
    }

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, IndentSize = 2 };

    public static string PathFor(ProfilePaths profile) => Path.Combine(profile.LocalAppData, "sbx", "claude-settings.json");

    /// <summary>
    /// Writes the file; returns its path, or null when the write was skipped. <paramref name="claudeConfig"/>: the session's
    /// <c>CLAUDE_CONFIG_DIR</c>, whose <c>settings.json</c> holds the user's status line. Every reason for a plain tag or a skip goes to <paramref name="warn"/>.
    /// </summary>
    public static string? Write(ProfilePaths profile, string claudeConfig, Action<string> warn)
    {
        var line = StatusLine(Path.Combine(claudeConfig, "settings.json"), warn);
        string path = PathFor(profile);
        string temp = path + ".sbx-tmp";
        try
        {
            if (LinkOnTheWay(profile.Root, path) is { } link)
            {
                warn($"Claude status line not tagged: {link} is a link");
                return null;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temp, new JsonObject { ["statusLine"] = line }.ToJsonString(Indented) + "\n");
            File.Move(temp, path, overwrite: true);
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            warn($"Claude status line not tagged: {path} not written ({e.Message})");
            return null;
        }
    }

    /// <summary>The tag composed with the user's <c>statusLine</c> from <paramref name="userSettings"/>, read through links.</summary>
    static JsonObject StatusLine(string userSettings, Action<string> warn)
    {
        JsonObject TagAlone() => new() { ["type"] = "command", ["command"] = TagCommand };

        JsonObject settings;
        try
        {
            if (!File.Exists(userSettings)) return TagAlone();
            settings = JsonNode.Parse(File.ReadAllText(userSettings)) as JsonObject ?? throw new JsonException("not an object");
        }
        catch (JsonException e)
        {
            warn($"Claude status line: {userSettings} doesn't parse ({e.Message}); the tag alone");
            return TagAlone();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warn($"Claude status line: {userSettings} unreadable ({e.Message}); the tag alone");
            return TagAlone();
        }

        switch (settings["statusLine"])
        {
            case null:
                return TagAlone();
            case JsonObject user when user["command"] is JsonValue v && v.TryGetValue(out string? command):
                string own = WithoutOldTag(command);
                if (own.Length == 0) return TagAlone();
                var line = (JsonObject)user.DeepClone();
                line["command"] = Wrap(own);
                return line;
            default:
                warn($"Claude status line: statusLine in {userSettings} has no string command; the tag alone");
                return TagAlone();
        }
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
