using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Sbx.Engine;

/// <summary>Builds a container's environment block (spec, Session environment).</summary>
public static class EnvironmentBuilder
{
    /// <summary>Options <c>ifort</c> / <c>icl</c> append to every command line (spec, Workarounds: <c>intel-z7</c>).</summary>
    static readonly string[] IntelFlagVariables = ["__INTEL_POST_FFLAGS", "__INTEL_POST_CFLAGS"];

    /// <summary>The MSBuild property every C++ project imports after its targets (spec, Workarounds: <c>intel-z7</c>).</summary>
    const string ForcedImportVariable = "ForceImportAfterCppTargets";

    /// <summary>Spec, Launch command technical design: the shell runs and removes it.</summary>
    public const string LaunchCommandVariable = "SBX_COMMAND";

    /// <summary>Reads the config's <c>environment</c> sources; throws <see cref="StartRefused"/> naming the variable and its source.</summary>
    public static ResolvedEnvironment Resolve(SandboxConfig c, ILogger? log = null) =>
        Resolve(c, Environment.GetEnvironmentVariable, ReadFileOrNull, log);

    internal static ResolvedEnvironment Resolve(SandboxConfig c, Func<string, string?> hostVariable, Func<string, string?> readFile, ILogger? log = null)
    {
        log ??= NullLogger.Instance;
        var hooks = WorkaroundHooks.Hooks(c.Workarounds);
        foreach (string name in c.Environment.Keys)
            if (WorkaroundHooks.Clash(name, hooks) is { } why)
                throw new StartRefused($"environment variable {name}: {why}");
        if (c.Workarounds.Contains(Workaround.IntelZ7)
            && c.Environment.Keys.FirstOrDefault(k => k.Equals(ForcedImportVariable, StringComparison.OrdinalIgnoreCase)) is { } forced)
            throw new StartRefused($"environment variable {forced}: conflicts with workaround intel-z7 — sbx forces its own MSBuild import, and MSBuild takes only one");
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var aliases = new Dictionary<string, AliasPath>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in c.Environment)
        {
            if (value is EnvValue.Alias a)
            {
                aliases[name] = a.Path;
                log.LogInformation("environment variable {Name} from {Source}", name, "config alias");
                continue;
            }
            values[name] = value switch
            {
                EnvValue.Literal l => l.Value,
                EnvValue.File f => readFile(f.Path) switch
                {
                    null => throw new StartRefused($"environment variable {name}: file source {f.Path} not found or unreadable"),
                    var text when text.Trim().Length == 0 => throw new StartRefused($"environment variable {name}: file source {f.Path} is empty"),
                    var text => text.Trim(),
                },
                EnvValue.Env e => hostVariable(e.Name) switch
                {
                    null => throw new StartRefused($"environment variable {name}: env source {e.Name} is not set"),
                    "" => throw new StartRefused($"environment variable {name}: env source {e.Name} is empty"),
                    var v => v,
                },
                _ => throw new ArgumentOutOfRangeException(nameof(c)),
            };
            log.LogInformation("environment variable {Name} from {Source}", name, value switch
            {
                EnvValue.File f => $"file {f.Path}",
                EnvValue.Env e => $"env {e.Name}",
                _ => "config string",
            });
        }
        return new ResolvedEnvironment(values, c.Workarounds, aliases);
    }

    /// <summary>
    /// <paramref name="sandboxName"/>: spec, Sandbox name — for <c>SBX_SANDBOX</c> and the prompt. <paramref name="claudeSettings"/>:
    /// the Claude settings file's path, null when it wasn't written — for <c>SBX_CLAUDE_SETTINGS</c>. <paramref name="launchCommand"/>:
    /// the launch command to run, null when none applies (spec, Launch command technical design) — for <c>SBX_COMMAND</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Build(ResolvedEnvironment env, ProfilePaths p, ContainerSpec spec,
        ShellKind shell, string shellExecutable, InstallLayout install, ushort? proxyPort, string sandboxName, string? claudeSettings,
        string? launchCommand) =>
        Build(env, p, spec, shell, shellExecutable, install, proxyPort, sandboxName, claudeSettings, launchCommand, LogonEnvironment.ForCurrentUser());

    internal static IReadOnlyDictionary<string, string> Build(ResolvedEnvironment env, ProfilePaths p, ContainerSpec spec,
        ShellKind shell, string shellExecutable, InstallLayout install, ushort? proxyPort, string sandboxName, string? claudeSettings,
        string? launchCommand, IReadOnlyDictionary<string, string> logon)
    {
        if (env.Aliases.Count > 0) throw new InvalidOperationException("alias values not expanded: call ResolvedEnvironment.ForSession first");
        var e = new Dictionary<string, string>(logon, StringComparer.OrdinalIgnoreCase);

        e["USERPROFILE"] = p.Root;
        e["HOME"] = p.Root;
        e["APPDATA"] = p.AppData;
        e["LOCALAPPDATA"] = p.LocalAppData;
        e["TEMP"] = p.Temp;
        e["TMP"] = p.Temp;
        e["DOTNET_CLI_HOME"] = p.Root;
        e["NUGET_PACKAGES"] = Path.Combine(p.Root, ".nuget", "packages");

        string bundleGit = Path.Combine(install.GitRoot, "cmd");   // first in every shell, after the shims: a host Git can't run in a container
        var leading = ShellCatalog.LeadingFolders(shell, install).Append(bundleGit).ToList();
        var path = leading.Concat((logon.GetValueOrDefault("PATH") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(entry => Path.IsPathFullyQualified(entry) && spec.IsReadable(entry) && !leading.Any(l => Paths.Equal(entry, l))))
            .ToList();
        foreach (string folder in ShellCatalog.Folders(shell, shellExecutable, install))
            if (!path.Any(entry => Paths.Equal(entry, folder))) path.Add(folder);
        e["PATH"] = string.Join(';', path);

        string systemRoot = logon.GetValueOrDefault("SystemRoot") ?? Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string programFiles = logon.GetValueOrDefault("ProgramFiles") ?? @"C:\Program Files";
        e["PSModulePath"] = string.Join(';',
            Path.Combine(programFiles, "WindowsPowerShell", "Modules"),
            Path.Combine(systemRoot, "system32", "WindowsPowerShell", "v1.0", "Modules"));

        if (spec.Network is not NetworkSpec.All)
        {
            e.Remove("HTTP_PROXY");
            e.Remove("HTTPS_PROXY");
        }
        if (proxyPort is { } port)
        {
            string proxy = $"http://127.0.0.1:{port}";
            e["HTTP_PROXY"] = proxy;
            e["HTTPS_PROXY"] = proxy;
        }

        e["CLAUDE_CONFIG_DIR"] = p.ClaudeConfig;
        e["CLAUDE_CODE_GIT_BASH_PATH"] = install.BashExe;
        if (claudeSettings is not null) e["SBX_CLAUDE_SETTINGS"] = claudeSettings;
        else e.Remove("SBX_CLAUDE_SETTINGS");
        e["SBX_SANDBOX"] = sandboxName;
        foreach (var (name, value) in ShellCatalog.Variables(shell, sandboxName, logon.GetValueOrDefault("PROMPT"))) e[name] = value;

        e.Remove(WorkaroundHooks.LauncherVariable);   // only sbx's launcher, or the config's own value below
        if (WorkaroundHooks.Hooks(env.Workarounds) is { Count: > 0 } hooks)
            foreach (var (name, value) in WorkaroundHooks.Variables(install, hooks)) e[name] = value;

        foreach (var (name, value) in env.Values) e[name] = value;

        if (env.Workarounds.Contains(Workaround.IntelZ7))
        {
            foreach (string name in IntelFlagVariables)
                e[name] = env.Values.TryGetValue(name, out var configured) ? $"{configured} /Z7" : "/Z7";
            e[ForcedImportVariable] = install.IntelZ7Targets;
        }

        if (launchCommand is not null) e[LaunchCommandVariable] = launchCommand;   // after the config's environment: it can't set or override one
        else e.Remove(LaunchCommandVariable);
        return e;
    }

    static string? ReadFileOrNull(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
