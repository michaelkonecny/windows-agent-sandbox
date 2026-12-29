using System.Text.Json.Nodes;

namespace Sbx.Engine;

/// <summary>An editable config file over its JSON tree: unknown keys are kept on save.</summary>
public sealed class ConfigDocument
{
    readonly JsonObject root;

    ConfigDocument(string path, JsonObject root) { Path = path; this.root = root; }

    public string Path { get; }

    /// <summary>Throws <see cref="ConfigException"/> when the file is missing or isn't a JSON object.</summary>
    public static ConfigDocument Open(string path) => new(System.IO.Path.GetFullPath(path), ConfigJson.Read(path));

    public ShellKind Shell
    {
        get => root["shell"] is JsonValue v && v.TryGetValue<string>(out var s) && ShellCatalog.TryParse(s, out var k) ? k : ShellKind.GitBash;
        set => root["shell"] = ShellCatalog.ConfigValue(value);
    }

    public NetworkPreset Network
    {
        get => root["network"] is JsonValue v && v.TryGetValue<string>(out var s) && NetworkPresets.TryParse(s, out var p) ? p : NetworkPreset.None;
        set => root["network"] = NetworkPresets.ConfigValue(value);
    }

    /// <summary>Spec, Launch command: "" when none; setting "" removes the key.</summary>
    public string Command
    {
        get => ConfigJson.CommandText(root);
        set => ConfigJson.SetCommand(root, value);
    }

    /// <summary>The known workarounds in the <c>workarounds</c> key; setting writes them in the listed order, and none removes the key.</summary>
    public IReadOnlyList<Workaround> Workarounds
    {
        get => root["workarounds"] is JsonArray list
            ? [.. list.OfType<JsonValue>()
                .Select(v => v.TryGetValue<string>(out var name) && Sbx.Engine.Workarounds.TryParse(name, out var w) ? (Workaround?)w : null)
                .OfType<Workaround>().Distinct()]
            : [];
        set
        {
            if (value.Count == 0) { root.Remove("workarounds"); return; }
            root["workarounds"] = new JsonArray([.. Enum.GetValues<Workaround>().Where(value.Contains)
                .Select(w => (JsonNode)JsonValue.Create(Sbx.Engine.Workarounds.ConfigValue(w)))]);
        }
    }

    public IReadOnlyList<ConfigMount> Mounts => [.. MountObjects().Select(ToMount)];

    public IReadOnlyList<KeyValuePair<string, EnvValue>> Environment =>
        root["environment"] is JsonObject env
            ? [.. env.Select(kv => (kv.Key, Value: ConfigJson.ParseEnvValue(kv.Value)))
                .Where(kv => kv.Value is not null)
                .Select(kv => new KeyValuePair<string, EnvValue>(kv.Key, kv.Value!))]
            : [];

    public void AddMount(ConfigMount mount)
    {
        var o = new JsonObject { ["source"] = mount.Source };
        if (mount.Target is not null) o["target"] = mount.Target;
        o["mode"] = ConfigJson.ModeValue(mount.Mode);
        MountArray().Add(o);
    }

    public void RemoveMount(int index) => MountArray().RemoveAt(MountIndexInArray(index));

    public void SetMountMode(int index, MountMode mode) => MountObjects()[index]["mode"] = ConfigJson.ModeValue(mode);

    public void SetVariable(string name, EnvValue value)
    {
        if (root["environment"] is not JsonObject env) root["environment"] = env = new JsonObject();
        env[name] = ConfigJson.EnvValueNode(value);
    }

    public void RemoveVariable(string name)
    {
        if (root["environment"] is JsonObject env) env.Remove(name);
    }

    /// <summary>Writes the file back: 2-space indent, unknown keys kept.</summary>
    public void Save() => ConfigJson.Write(Path, root);

    static ConfigMount ToMount(JsonObject o)
    {
        string Str(string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        ConfigJson.TryParseMode(Str("mode"), out var mode);
        string target = Str("target");
        return new ConfigMount(Str("source"), mode, target.Length > 0 ? target : null);
    }

    JsonArray MountArray()
    {
        if (root["mounts"] is not JsonArray a) root["mounts"] = a = new JsonArray();
        return a;
    }

    List<JsonObject> MountObjects() => root["mounts"] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    int MountIndexInArray(int index) => MountArray().IndexOf(MountObjects()[index]);
}
