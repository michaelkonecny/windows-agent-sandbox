using System.Text.Json.Nodes;

namespace Sbx.Engine;

/// <summary>Loads, validates and resolves a sandbox's config file; scaffolds a new one.</summary>
public static class ConfigLoader
{
    /// <summary>Throws <see cref="ConfigException"/> naming the key or mount.</summary>
    public static LoadResult Load(SandboxRef sandbox) =>
        Load(sandbox, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>Writes <c>.sbx\config.json</c> with <c>sbx init</c>'s defaults; refuses an existing file. Returns its path.</summary>
    public static string Scaffold(string projectFolder)
    {
        string path = SandboxRef.DefaultConfigPath(projectFolder);
        if (File.Exists(path)) throw new ConfigException($"config already exists: {path}");
        var root = new JsonObject
        {
            ["mounts"] = new JsonArray(new JsonObject { ["source"] = ".", ["mode"] = "rw" }),
            ["shell"] = ShellCatalog.ConfigValue(ShellKind.GitBash),
            ["network"] = NetworkPresets.ConfigValue(NetworkPreset.None),
        };
        ConfigJson.Write(path, root);
        return path;
    }

    internal static LoadResult Load(SandboxRef sandbox, string home)
    {
        string project = sandbox.NormalizedFolder;
        string configPath = sandbox.EffectiveConfigPath;
        var root = ConfigJson.Read(configPath);
        var warnings = new List<string>();
        string Where(string what) => $"config {configPath}: {what}";

        var mounts = new List<Mount>();
        var sources = new HashSet<string>(Paths.Comparer);
        var targets = new HashSet<AliasPath>(new AliasPathComparer());
        if (root["mounts"] is { } mountsNode)
        {
            if (mountsNode is not JsonArray array) throw new ConfigException(Where("`mounts` must be a list"));
            foreach (var item in array)
            {
                if (item is not JsonObject m) throw new ConfigException(Where("each entry of `mounts` must be an object"));
                string rawSource = String(m, "source", Where) ?? throw new ConfigException(Where("a mount has no `source`"));
                string source = Paths.Resolve(rawSource, project, home);
                string modeText = String(m, "mode", Where) ?? "ro";
                if (!ConfigJson.TryParseMode(modeText, out var mode))
                    throw new ConfigException(Where($"mount '{rawSource}': mode '{modeText}' is not `ro` or `rw`"));
                if (!sources.Add(source)) throw new ConfigException(Where($"duplicate mount source {source}"));

                AliasPath? aliasTarget = null;
                if (String(m, "target", Where) is { } target)
                {
                    if (!AliasPath.HasPrefix(target))
                        warnings.Add($"mount '{rawSource}': target '{target}' ignored — only `@profile/<path>` or `@session/<path>` is supported; mounted at its real path");
                    else
                    {
                        try { aliasTarget = AliasPath.Parse(target, rootAllowed: false)!; }
                        catch (FormatException e) { throw new ConfigException(Where($"mount '{rawSource}': target '{target}' {e.Message}")); }
                        if (!targets.Add(aliasTarget)) throw new ConfigException(Where($"duplicate mount target {target}"));
                    }
                }
                if (!File.Exists(source) && !Directory.Exists(source))
                    throw new ConfigException($"mount '{rawSource}': source does not exist: {source}");
                mounts.Add(new Mount(source, mode, aliasTarget));
            }
        }

        var shell = ShellKind.GitBash;
        if (String(root, "shell", Where) is { } shellText && !ShellCatalog.TryParse(shellText, out shell))
            throw new ConfigException(Where($"unknown shell '{shellText}' (git-bash, cmd, powershell, pwsh)"));

        var network = NetworkPreset.None;
        if (String(root, "network", Where) is { } netText && !NetworkPresets.TryParse(netText, out network))
            throw new ConfigException(Where($"unknown network '{netText}' (none, claude-api-only, all)"));

        var environment = new Dictionary<string, EnvValue>(StringComparer.OrdinalIgnoreCase);
        if (root["environment"] is { } envNode)
        {
            if (envNode is not JsonObject env) throw new ConfigException(Where("`environment` must be an object"));
            foreach (var (name, node) in env)
            {
                var value = ConfigJson.ParseEnvValue(node)
                    ?? throw new ConfigException(Where($"environment variable {name}: value must be a string, {{ \"file\": \"<path>\" }} or {{ \"env\": \"<NAME>\" }}"));
                environment[name] = value switch
                {
                    EnvValue.File f => new EnvValue.File(Paths.Resolve(f.Path, project, home)),
                    EnvValue.Literal l => AliasValue(name, l.Value, Where) is { } alias ? new EnvValue.Alias(alias) : l,
                    _ => value,
                };
            }
        }

        var workarounds = new List<Workaround>();
        if (root["workarounds"] is { } waNode)
        {
            if (waNode is not JsonArray list) throw new ConfigException(Where("`workarounds` must be a list of names"));
            foreach (var item in list)
            {
                if (item is not JsonValue v || !v.TryGetValue<string>(out var name)) throw new ConfigException(Where("`workarounds` must be a list of names"));
                if (!Workarounds.TryParse(name, out var w))
                    throw new ConfigException(Where($"unknown workaround '{name}' (known: {string.Join(", ", Enum.GetValues<Workaround>().Select(Workarounds.ConfigValue))})"));
                if (!workarounds.Contains(w)) workarounds.Add(w);
            }
        }

        var config = new SandboxConfig(project, configPath, mounts, shell, network, environment)
        {
            Workarounds = workarounds,
            Command = ConfigJson.CommandOrNull(String(root, "command", Where)),
        };
        return new LoadResult(config, warnings);
    }

    /// <summary>The alias a string value names, or null when it names none; refuses <c>..</c>, <c>;</c> and paths outside the alias.</summary>
    static AliasPath? AliasValue(string name, string value, Func<string, string> where)
    {
        try
        {
            var alias = AliasPath.Parse(value, rootAllowed: true);
            if (alias is not null && value.Contains(';')) throw new FormatException("must not contain `;` — lists aren't split");
            return alias;
        }
        catch (FormatException e) { throw new ConfigException(where($"environment variable {name}: '{value}' {e.Message}")); }
    }

    static string? String(JsonObject o, string key, Func<string, string> where)
    {
        if (o[key] is not { } node) return null;
        if (node is JsonValue v && v.TryGetValue<string>(out var s)) return s;
        throw new ConfigException(where($"`{key}` must be a string"));
    }
}
