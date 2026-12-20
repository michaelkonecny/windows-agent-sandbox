using System.Text.Json.Nodes;

namespace Sbx.Engine;

/// <summary>The user settings file, editable over its JSON tree: unknown keys are kept on save (spec, User settings).</summary>
public sealed class SettingsDocument
{
    readonly JsonObject root;

    SettingsDocument(string path, JsonObject root) { Path = path; this.root = root; }

    public string Path { get; }

    /// <summary>No file → an empty document; throws <see cref="ConfigException"/> when the file isn't a JSON object.</summary>
    public static SettingsDocument Open(DataFolder data) => new(data.Settings, UserSettings.Read(data.Settings) ?? []);

    /// <summary>"" when none; setting "" removes the key.</summary>
    public string Command
    {
        get => ConfigJson.CommandText(root);
        set => ConfigJson.SetCommand(root, value);
    }

    /// <summary>Writes the file, creating it when missing: 2-space indent, unknown keys kept.</summary>
    public void Save() => ConfigJson.Write(Path, root);
}
