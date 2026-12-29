using Sbx.Engine;

namespace Sbx.Engine.Tests.SessionEnvironmentTests;

public class EnvironmentBuilderTests
{
    const string Project = @"C:\Users\u\code\app";
    static readonly InstallLayout Install = new(@"C:\tools\sbx");
    static readonly ProfilePaths Profile = ProfilePaths.For(@"C:\Users\u\AppData\Local\sbx\p\abc123");

    static readonly Dictionary<string, string> Logon = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SystemRoot"] = @"C:\Windows",
        ["USERPROFILE"] = @"C:\Users\u",
        ["APPDATA"] = @"C:\Users\u\AppData\Roaming",
        ["TEMP"] = @"C:\Users\u\AppData\Local\Temp",
        ["PATH"] = @"C:\Windows\system32;C:\Windows;C:\Users\u\AppData\Local\Microsoft\WindowsApps;C:\Users\u\code\other\bin;C:\Program Files\Git\cmd",
        ["PSModulePath"] = @"C:\Users\u\Documents\WindowsPowerShell\Modules;C:\Program Files\WindowsPowerShell\Modules",
        ["HTTPS_PROXY"] = "http://corp:8080",
        ["FROM_LOGON"] = "yes",
    };

    static ContainerSpec Spec(NetworkSpec? network = null) => new(
        ReadOnly: [@"C:\Windows", @"C:\Program Files", Install.Folder],
        ReadWrite: [Project, Profile.Root],
        Denied: [@"C:\Users\u\code\other"],
        Enumerate: [@"C:\"],
        network ?? new NetworkSpec.None(), Project, "cmd", new Dictionary<string, string>());

    static SandboxConfig Config(ShellKind shell = ShellKind.Cmd, NetworkPreset network = NetworkPreset.None, Dictionary<string, EnvValue>? env = null,
        Workaround[]? workarounds = null) =>
        new(Project, Project + @"\.sbx\config.json", [], shell, network, env ?? []) { Workarounds = workarounds ?? [] };

    static IReadOnlyDictionary<string, string> Build(SandboxConfig c, ResolvedEnvironment? env = null, ushort? port = null, string shellExe = @"C:\Windows\System32\cmd.exe",
        IReadOnlyDictionary<string, string>? logon = null, string? claudeSettings = null, string? launchCommand = null) =>
        EnvironmentBuilder.Build(env ?? EnvironmentBuilder.Resolve(c, _ => null, _ => null), Profile,
            Spec(port is { } p ? new NetworkSpec.ViaProxy(p) : null), c.Shell, shellExe, Install, port, "app (ci.json)", claudeSettings, launchCommand,
            logon ?? Logon);

    [Fact]
    public void AliasStringsBecomeFullPathsForTheSessionAndOverrideSbxsClaudeConfigDir()
    {
        var config = Config(env: new()
        {
            ["CLAUDE_CONFIG_DIR"] = new EnvValue.Alias(AliasPath.InSession("claude")),
            ["MY_PROFILE"] = new EnvValue.Alias(AliasPath.InProfile("")),
        });
        string session = Profile.SessionFolder("s1");

        var resolved = EnvironmentBuilder.Resolve(config, _ => null, _ => null);
        var e = Build(config, resolved.ForSession(Profile.Root, session));

        Assert.Equal(@"C:\Users\u\AppData\Local\sbx\p\abc123\s\s1\claude", e["CLAUDE_CONFIG_DIR"]);
        Assert.Equal(Profile.Root, e["MY_PROFILE"]);
        Assert.Contains("CLAUDE_CONFIG_DIR", resolved.Names);
        Assert.False(Directory.Exists(session));
    }

    [Fact]
    public void AliasNotBoundToASessionIsAProgrammingError()
    {
        var config = Config(env: new() { ["X"] = new EnvValue.Alias(AliasPath.InSession("x")) });
        Assert.Throws<InvalidOperationException>(() => Build(config));
    }

    [Fact]
    public void LaunchCommandGoesInSbxCommandOverLogonAndConfigValues()
    {
        var config = Config(env: new() { ["SBX_COMMAND"] = new EnvValue.Literal("from config") });
        var logon = new Dictionary<string, string>(Logon) { ["SBX_COMMAND"] = "from logon" };

        Assert.Equal("claude --resume", Build(config, logon: logon, launchCommand: "claude --resume")["SBX_COMMAND"]);
        Assert.Equal("claude", Build(Config(), launchCommand: "claude")["SBX_COMMAND"]);
    }

    [Fact]
    public void NoLaunchCommandRemovesSbxCommandEvenWhenLogonOrConfigSetsIt()
    {
        var config = Config(env: new() { ["sbx_command"] = new EnvValue.Literal("from config") });
        var logon = new Dictionary<string, string>(Logon) { ["SBX_COMMAND"] = "from logon" };

        Assert.False(Build(Config(), logon: logon).ContainsKey("SBX_COMMAND"));
        Assert.False(Build(config).ContainsKey("SBX_COMMAND"));
    }

    [Theory]
    [InlineData(ShellKind.Cmd, "PROMPT")]
    [InlineData(ShellKind.GitBash, "PROMPT_COMMAND")]
    [InlineData(ShellKind.PowerShell, null)]
    [InlineData(ShellKind.Pwsh, null)]
    public void SandboxNameAndPromptVariablesPerShell(ShellKind shell, string? promptVariable)
    {
        var env = Build(Config(shell));
        Assert.Equal("app (ci.json)", env["SBX_SANDBOX"]);
        foreach (string v in new[] { "PROMPT", "PROMPT_COMMAND" })
            Assert.Equal(v == promptVariable, env.ContainsKey(v));
    }

    [Fact]
    public void CmdPromptKeepsTheLogonPrompt()
    {
        var logon = new Dictionary<string, string>(Logon, StringComparer.OrdinalIgnoreCase) { ["PROMPT"] = "$N$G" };
        Assert.Equal("(sbx:app (ci.json)) $N$G", Build(Config(), logon: logon)["PROMPT"]);
    }

    [Fact]
    public void ConfigEnvironmentOverridesTheSandboxNameAndPrompt()
    {
        var config = Config(env: new() { ["SBX_SANDBOX"] = new EnvValue.Literal("mine"), ["PROMPT"] = new EnvValue.Literal("$G") });
        var env = Build(config);
        Assert.Equal("mine", env["SBX_SANDBOX"]);
        Assert.Equal("$G", env["PROMPT"]);
    }

    [Fact]
    public void StartsFromTheLogonBlockNotTheProcessEnvironment()
    {
        Environment.SetEnvironmentVariable("SBX_PROCESS_ONLY", "1");
        var env = Build(Config());
        Assert.Equal("yes", env["FROM_LOGON"]);
        Assert.False(env.ContainsKey("SBX_PROCESS_ONLY"));
    }

    [Fact]
    public void ProfileVariablesPointAtTheProfileInTheStandardLayout()
    {
        var env = Build(Config());
        Assert.Equal(Profile.Root, env["USERPROFILE"]);
        Assert.Equal(Profile.Root, env["HOME"]);
        Assert.Equal(@"C:\Users\u\AppData\Local\sbx\p\abc123\AppData\Roaming", env["APPDATA"]);
        Assert.Equal(@"C:\Users\u\AppData\Local\sbx\p\abc123\AppData\Local", env["LOCALAPPDATA"]);
        Assert.Equal(@"C:\Users\u\AppData\Local\sbx\p\abc123\AppData\Local\Temp", env["TEMP"]);
        Assert.Equal(env["TEMP"], env["TMP"]);
        Assert.Equal(Profile.Root, env["DOTNET_CLI_HOME"]);
        Assert.Equal(@"C:\Users\u\AppData\Local\sbx\p\abc123\.nuget\packages", env["NUGET_PACKAGES"]);
    }

    [Fact]
    public void PathKeepsReadableEntriesAndAppendsTheShellsFolders()
    {
        var env = Build(Config(ShellKind.GitBash), shellExe: Install.BashExe);
        Assert.Equal(
            @"C:\tools\sbx\shims;C:\tools\sbx\git\cmd;C:\Windows\system32;C:\Windows;C:\Program Files\Git\cmd;C:\tools\sbx\git\ucrt64\bin;C:\tools\sbx\git\usr\bin",
            env["PATH"]);
    }

    [Fact]
    public void PathDoesNotRepeatAShellFolderAlreadyOnIt()
    {
        var env = Build(Config());
        Assert.Equal(@"C:\tools\sbx\git\cmd;C:\Windows\system32;C:\Windows;C:\Program Files\Git\cmd", env["PATH"]);
    }

    [Theory]
    [InlineData(ShellKind.GitBash, @"C:\tools\sbx\git\usr\bin\bash.exe")]
    [InlineData(ShellKind.Cmd, @"C:\Windows\System32\cmd.exe")]
    [InlineData(ShellKind.PowerShell, @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe")]
    [InlineData(ShellKind.Pwsh, @"C:\Program Files\PowerShell\7\pwsh.exe")]
    public void TheBundlesGitComesFirstInEveryShell(ShellKind shell, string exe)
    {
        var entries = Build(Config(shell), shellExe: exe)["PATH"].Split(';');
        if (shell == ShellKind.GitBash) Assert.Equal(@"C:\tools\sbx\shims", entries[0]);   // the claude shim, ahead of all
        Assert.Equal(@"C:\tools\sbx\git\cmd", entries[shell == ShellKind.GitBash ? 1 : 0]);
        Assert.Single(entries, e => e.Equals(@"C:\tools\sbx\git\cmd", StringComparison.OrdinalIgnoreCase));
        Assert.True(Array.IndexOf(entries, @"C:\Program Files\Git\cmd") > 0);   // the host's Git comes after
    }

    [Fact]
    public void PsModulePathIsTheSystemModuleFoldersOnly()
    {
        var env = Build(Config(ShellKind.PowerShell), shellExe: @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe");
        Assert.Equal(@"C:\Program Files\WindowsPowerShell\Modules;C:\Windows\system32\WindowsPowerShell\v1.0\Modules", env["PSModulePath"]);
    }

    [Fact]
    public void ProxyVariablesOnlyForClaudeApiOnly()
    {
        var proxied = Build(Config(network: NetworkPreset.ClaudeApiOnly), port: 50123);
        Assert.Equal("http://127.0.0.1:50123", proxied["HTTP_PROXY"]);
        Assert.Equal("http://127.0.0.1:50123", proxied["HTTPS_PROXY"]);

        var none = Build(Config(network: NetworkPreset.None));
        Assert.False(none.ContainsKey("HTTPS_PROXY"));
        Assert.False(none.ContainsKey("HTTP_PROXY"));
    }

    [Theory]
    [InlineData(ShellKind.GitBash, true)]
    [InlineData(ShellKind.Cmd, false)]
    public void ClaudeCodeVariablesAlwaysAndCheInvokingOnlyForGitBash(ShellKind shell, bool cheInvoking)
    {
        var env = Build(Config(shell), shellExe: shell == ShellKind.GitBash ? Install.BashExe : @"C:\Windows\System32\cmd.exe");
        Assert.Equal(Profile.ClaudeConfig, env["CLAUDE_CONFIG_DIR"]);
        Assert.Equal(Install.BashExe, env["CLAUDE_CODE_GIT_BASH_PATH"]);
        Assert.Equal(cheInvoking, env.TryGetValue("CHERE_INVOKING", out var v) && v == "1");
    }

    [Fact]
    public void ClaudeSettingsVariableOnlyWhenTheFileWasWritten()
    {
        const string file = @"C:\Users\u\AppData\Local\sbx\p\abc123\AppData\Local\sbx\claude-settings.json";
        Assert.Equal(file, Build(Config(), claudeSettings: file)["SBX_CLAUDE_SETTINGS"]);
        Assert.False(Build(Config()).ContainsKey("SBX_CLAUDE_SETTINGS"));
        Assert.False(Build(Config(), logon: new Dictionary<string, string>(Logon) { ["SBX_CLAUDE_SETTINGS"] = "stale" }).ContainsKey("SBX_CLAUDE_SETTINGS"));
    }

    [Fact]
    public void ConfigEnvironmentResolvesStringsFilesAndHostVariablesLast()
    {
        var config = Config(env: new()
        {
            ["PLAIN"] = new EnvValue.Literal("as is "),
            ["TOKEN"] = new EnvValue.File(@"C:\secrets\token"),
            ["GH"] = new EnvValue.Env("GH_TOKEN"),
            ["TEMP"] = new EnvValue.Literal("override"),
        });
        var resolved = EnvironmentBuilder.Resolve(config,
            name => name == "GH_TOKEN" ? "gh-value" : null,
            path => path == @"C:\secrets\token" ? "  file-value\r\n" : null);

        var env = Build(config, resolved);

        Assert.Equal("as is ", env["PLAIN"]);
        Assert.Equal("file-value", env["TOKEN"]);
        Assert.Equal("gh-value", env["GH"]);
        Assert.Equal("override", env["TEMP"]);
    }

    [Theory]
    [InlineData("file", @"C:\secrets\missing", null, "TOKEN", @"C:\secrets\missing")]
    [InlineData("file", @"C:\secrets\empty", "  \r\n", "TOKEN", @"C:\secrets\empty")]
    [InlineData("env", "UNSET_VAR", null, "TOKEN", "UNSET_VAR")]
    [InlineData("env", "EMPTY_VAR", "", "TOKEN", "EMPTY_VAR")]
    public void MissingOrEmptySourcesAreRefusedNamingTheVariableAndSource(string kind, string source, string? value, string var, string named)
    {
        EnvValue v = kind == "file" ? new EnvValue.File(source) : new EnvValue.Env(source);
        var config = Config(env: new() { [var] = v });

        var e = Assert.Throws<StartRefused>(() => EnvironmentBuilder.Resolve(config, n => n == source ? value : null, p => p == source ? value : null));

        Assert.Contains(var, e.Message);
        Assert.Contains(named, e.Message);
        Assert.Contains(kind, e.Message);
    }

    [Fact]
    public void ResolvedEnvironmentAndLogsNameVariablesOnly()
    {
        const string secret = "s3cr3t-token-value";
        var log = new ListLogger();
        var config = Config(env: new() { ["TOKEN"] = new EnvValue.File(@"C:\t"), ["GH"] = new EnvValue.Env("GH_TOKEN"), ["S"] = new EnvValue.Literal(secret) });

        var resolved = EnvironmentBuilder.Resolve(config, _ => secret, _ => secret, log);
        Build(config, resolved);

        Assert.DoesNotContain(secret, resolved.ToString());
        Assert.Contains("TOKEN", resolved.ToString());
        Assert.NotEmpty(log.Lines);
        Assert.DoesNotContain(secret, log.All);
    }

    static readonly string[] HookVariables = ["COR_ENABLE_PROFILING", "COR_PROFILER", "COR_PROFILER_PATH_64", "COR_PROFILER_PATH_32",
        "CORECLR_ENABLE_PROFILING", "CORECLR_PROFILER", "CORECLR_PROFILER_PATH_64", "CORECLR_PROFILER_PATH_32", "SBX_WORKAROUND_HOOKS"];

    [Theory]
    [InlineData(new[] { Workaround.WaitNamedPipe }, "wait-named-pipe")]
    [InlineData(new[] { Workaround.VsUnicodeOutput }, "vs-unicode-output")]
    [InlineData(new[] { Workaround.FindNamedPipe }, "find-named-pipe")]
    [InlineData(new[] { Workaround.VsUnicodeOutput, Workaround.WaitNamedPipe }, "wait-named-pipe,vs-unicode-output")]
    [InlineData(new[] { Workaround.VsCommonRegistry }, "vs-common-registry")]
    [InlineData(new[] { Workaround.VsUnicodeOutput, Workaround.VsCommonRegistry, Workaround.FindNamedPipe, Workaround.WaitNamedPipe }, "wait-named-pipe,find-named-pipe,vs-common-registry,vs-unicode-output")]
    [InlineData(new[] { Workaround.ClaudeVoice, Workaround.WaitNamedPipe }, "wait-named-pipe,claude-voice")]
    [InlineData(new[] { Workaround.ClaudeVoice, Workaround.VsUnicodeOutput, Workaround.VsCommonRegistry, Workaround.FindNamedPipe, Workaround.WaitNamedPipe },
        "wait-named-pipe,find-named-pipe,vs-common-registry,vs-unicode-output,claude-voice")]
    public void HookWorkaroundsLoadTheHookDllAndNameTheirHooks(Workaround[] on, string hooks)
    {
        var env = Build(Config(workarounds: on));

        Assert.Equal("1", env["COR_ENABLE_PROFILING"]);
        Assert.Equal("{2D2CAFA2-B237-4218-85EB-8743A6EC34AE}", env["COR_PROFILER"]);
        Assert.Equal(@"C:\tools\sbx\workaround-hooks\x64\workaround-hooks.dll", env["COR_PROFILER_PATH_64"]);
        Assert.Equal(@"C:\tools\sbx\workaround-hooks\x86\workaround-hooks.dll", env["COR_PROFILER_PATH_32"]);
        Assert.Equal(hooks, env["SBX_WORKAROUND_HOOKS"]);
    }

    [Theory]
    [InlineData(new[] { Workaround.WaitNamedPipe })]
    [InlineData(new[] { Workaround.ClaudeVoice, Workaround.VsUnicodeOutput, Workaround.WaitNamedPipe })]
    public void WaitNamedPipeAlsoLoadsTheHookDllIntoModernDotNet(Workaround[] on)
    {
        var env = Build(Config(workarounds: on));

        Assert.Equal("1", env["CORECLR_ENABLE_PROFILING"]);
        Assert.Equal("{2D2CAFA2-B237-4218-85EB-8743A6EC34AE}", env["CORECLR_PROFILER"]);
        Assert.Equal(@"C:\tools\sbx\workaround-hooks\x64\workaround-hooks.dll", env["CORECLR_PROFILER_PATH_64"]);
        Assert.Equal(@"C:\tools\sbx\workaround-hooks\x86\workaround-hooks.dll", env["CORECLR_PROFILER_PATH_32"]);
    }

    [Theory]
    [InlineData(new[] { Workaround.FindNamedPipe })]
    [InlineData(new[] { Workaround.VsUnicodeOutput, Workaround.VsCommonRegistry, Workaround.FindNamedPipe })]
    public void OtherProfilerLoadedWorkaroundsLeaveModernDotNetAlone(Workaround[] on)
    {
        var env = Build(Config(workarounds: on));

        Assert.True(env.ContainsKey("COR_PROFILER"));
        foreach (string v in HookVariables.Where(v => v.StartsWith("CORECLR_", StringComparison.Ordinal))) Assert.False(env.ContainsKey(v), v);
    }

    [Fact]
    public void ClaudeVoiceAloneNamesItsHookAndSetsTheLauncherWithoutTheProfiler()
    {
        var env = Build(Config(workarounds: [Workaround.ClaudeVoice]));

        Assert.Equal("claude-voice", env["SBX_WORKAROUND_HOOKS"]);
        Assert.Equal(@"C:\tools\sbx\workaround-hooks\x64\with-hooks.exe", env["SBX_CLAUDE_LAUNCHER"]);
        foreach (string v in HookVariables.Where(v => v.StartsWith("COR", StringComparison.Ordinal))) Assert.False(env.ContainsKey(v), v);
    }

    [Theory]
    [InlineData(new Workaround[0])]
    [InlineData(new[] { Workaround.WaitNamedPipe })]
    public void WithoutClaudeVoiceTheLauncherVariableIsRemoved(Workaround[] on)
    {
        var logon = new Dictionary<string, string>(Logon, StringComparer.OrdinalIgnoreCase) { ["SBX_CLAUDE_LAUNCHER"] = @"C:\from-logon.exe" };

        var env = Build(Config(workarounds: on), logon: logon);

        Assert.False(env.ContainsKey("SBX_CLAUDE_LAUNCHER"));
    }

    [Fact]
    public void WithoutHookWorkaroundsSbxSetsNoHookVariables()
    {
        var logon = new Dictionary<string, string>(Logon, StringComparer.OrdinalIgnoreCase) { ["COR_PROFILER"] = "{from-logon}" };

        var env = Build(Config(), logon: logon);

        Assert.Equal("{from-logon}", env["COR_PROFILER"]);
        foreach (string v in HookVariables.Where(v => v != "COR_PROFILER")) Assert.False(env.ContainsKey(v), v);
    }

    [Theory]
    [InlineData("COR_ENABLE_PROFILING", Workaround.WaitNamedPipe)]
    [InlineData("cor_profiler", Workaround.WaitNamedPipe)]
    [InlineData("COR_PROFILER_PATH", Workaround.VsUnicodeOutput)]
    [InlineData("COR_PROFILER_PATH_64", Workaround.VsUnicodeOutput)]
    [InlineData("CORECLR_ENABLE_PROFILING", Workaround.WaitNamedPipe)]
    [InlineData("coreclr_profiler", Workaround.WaitNamedPipe)]
    [InlineData("CORECLR_PROFILER_PATH", Workaround.WaitNamedPipe)]
    [InlineData("CORECLR_PROFILER_PATH_32", Workaround.WaitNamedPipe)]
    [InlineData("sbx_workaround_hooks", Workaround.WaitNamedPipe)]
    [InlineData("SBX_WORKAROUND_HOOKS", Workaround.ClaudeVoice)]
    [InlineData("sbx_claude_launcher", Workaround.ClaudeVoice)]
    public void HookWorkaroundsRefuseHookVariablesInTheConfig(string name, Workaround on)
    {
        var config = Config(env: new() { [name] = new EnvValue.Literal("x") }, workarounds: [on]);

        var e = Assert.Throws<StartRefused>(() => EnvironmentBuilder.Resolve(config, _ => null, _ => null));

        Assert.Contains(name, e.Message);
    }

    [Fact]
    public void HookVariablesInTheConfigAreAllowedWithoutHookWorkarounds()
    {
        var config = Config(env: new() { ["COR_PROFILER"] = new EnvValue.Literal("{mine}"), ["SBX_WORKAROUND_HOOKS"] = new EnvValue.Literal("x") });

        var env = Build(config);

        Assert.Equal("{mine}", env["COR_PROFILER"]);
        Assert.Equal("x", env["SBX_WORKAROUND_HOOKS"]);
    }

    [Fact]
    public void ProfilerVariablesInTheConfigAreAllowedWithOnlyClaudeVoice()
    {
        var config = Config(env: new() { ["COR_PROFILER"] = new EnvValue.Literal("{mine}") }, workarounds: [Workaround.ClaudeVoice]);

        var env = Build(config);

        Assert.Equal("{mine}", env["COR_PROFILER"]);
    }

    [Theory]
    [InlineData(Workaround.FindNamedPipe)]
    [InlineData(Workaround.ClaudeVoice)]
    public void ModernDotNetProfilerVariablesInTheConfigAreAllowedWithoutWaitNamedPipe(Workaround on)
    {
        var config = Config(env: new() { ["CORECLR_PROFILER"] = new EnvValue.Literal("{mine}") }, workarounds: [on]);

        var env = Build(config);

        Assert.Equal("{mine}", env["CORECLR_PROFILER"]);
    }

    [Fact]
    public void TheLauncherVariableInTheConfigIsAllowedWithoutClaudeVoice()
    {
        var config = Config(env: new() { ["SBX_CLAUDE_LAUNCHER"] = new EnvValue.Literal("mine") }, workarounds: [Workaround.WaitNamedPipe]);

        var env = Build(config);

        Assert.Equal("mine", env["SBX_CLAUDE_LAUNCHER"]);
    }

    [Fact]
    public void IntelZ7SetsBothIntelFlagVariablesWithoutTheHookDll()
    {
        var env = Build(Config(workarounds: [Workaround.IntelZ7]));

        Assert.Equal("/Z7", env["__INTEL_POST_FFLAGS"]);
        Assert.Equal("/Z7", env["__INTEL_POST_CFLAGS"]);
        Assert.Equal(@"C:\tools\sbx\msbuild\sbx-intel-z7.targets", env["ForceImportAfterCppTargets"]);
        foreach (string v in HookVariables) Assert.False(env.ContainsKey(v), v);
    }

    [Fact]
    public void IntelZ7AppendsToAFlagVariableTheConfigSets()
    {
        var config = Config(env: new() { ["__intel_post_fflags"] = new EnvValue.Literal("/warn:all") }, workarounds: [Workaround.IntelZ7]);

        var env = Build(config);

        Assert.Equal("/warn:all /Z7", env["__INTEL_POST_FFLAGS"]);
        Assert.Equal("/Z7", env["__INTEL_POST_CFLAGS"]);
    }

    [Fact]
    public void WithoutIntelZ7SbxSetsNoIntelFlagVariables()
    {
        var env = Build(Config(workarounds: [Workaround.WaitNamedPipe]));

        Assert.False(env.ContainsKey("__INTEL_POST_FFLAGS"));
        Assert.False(env.ContainsKey("__INTEL_POST_CFLAGS"));
        Assert.False(env.ContainsKey("ForceImportAfterCppTargets"));
    }

    [Theory]
    [InlineData("ForceImportAfterCppTargets")]
    [InlineData("forceimportaftercpptargets")]
    public void IntelZ7RefusesAForcedImportInTheConfig(string name)
    {
        var config = Config(env: new() { [name] = new EnvValue.Literal(@"C:\mine.targets") }, workarounds: [Workaround.IntelZ7]);

        var e = Assert.Throws<StartRefused>(() => EnvironmentBuilder.Resolve(config, _ => null, _ => null));

        Assert.Contains(name, e.Message);
    }

    [Fact]
    public void AForcedImportInTheConfigIsAllowedWithoutIntelZ7()
    {
        var config = Config(env: new() { ["ForceImportAfterCppTargets"] = new EnvValue.Literal(@"C:\mine.targets") });

        Assert.Equal(@"C:\mine.targets", Build(config)["ForceImportAfterCppTargets"]);
    }
}
