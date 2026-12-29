using Sbx.Engine;

namespace Sbx.Engine.Tests.Config;

public sealed class ConfigLoaderTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("sbx-config-").FullName;
    readonly string project;
    readonly string home;

    public ConfigLoaderTests()
    {
        project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        home = Directory.CreateDirectory(Path.Combine(root, "home")).FullName;
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    string WriteConfig(string json, string? path = null)
    {
        path ??= SandboxRef.DefaultConfigPath(project);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
        return path;
    }

    LoadResult Load(string? configPath = null) => ConfigLoader.Load(new SandboxRef(project, configPath), home);

    [Fact]
    public void ScaffoldWritesInitDefaultsThatLoadBack()
    {
        string path = ConfigLoader.Scaffold(project);

        Assert.Equal(Path.Combine(project, ".sbx", "config.json"), path);
        var config = Load().Config;
        Assert.Equal([new Mount(project, MountMode.ReadWrite, null)], config.Mounts);
        Assert.Equal(ShellKind.GitBash, config.Shell);
        Assert.Equal(NetworkPreset.None, config.Network);
        Assert.Empty(config.Environment);
    }

    [Fact]
    public void ScaffoldOverAnExistingFileIsRefusedAndLeavesItByteIdentical()
    {
        string path = WriteConfig("{ \"shell\": \"cmd\" }");
        byte[] before = File.ReadAllBytes(path);

        var e = Assert.Throws<ConfigException>(() => ConfigLoader.Scaffold(project));

        Assert.Contains("already exists", e.Message);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void FullConfigResolvesEveryField()
    {
        Directory.CreateDirectory(Path.Combine(home, "tools"));
        Directory.CreateDirectory(Path.Combine(home, ".ssh"));
        WriteConfig("""
            {
              "mounts": [
                { "source": ".", "mode": "rw" },
                { "source": "~/tools", "mode": "ro" },
                { "source": "~/.ssh", "target": "@profile/.ssh", "mode": "ro" }
              ],
              "shell": "pwsh",
              "network": "claude-api-only",
              "environment": {
                "A": "1",
                "TOKEN": { "file": "~/.sbx/token" },
                "GH_TOKEN": { "env": "GH_TOKEN" }
              }
            }
            """);

        var (config, warnings) = Load();

        Assert.Empty(warnings);
        Assert.Equal(project, config.ProjectFolder);
        Assert.Equal(SandboxRef.DefaultConfigPath(project), config.ConfigPath);
        Assert.Equal(
            [
                new Mount(project, MountMode.ReadWrite, null),
                new Mount(Path.Combine(home, "tools"), MountMode.ReadOnly, null),
                new Mount(Path.Combine(home, ".ssh"), MountMode.ReadOnly, AliasPath.InProfile(".ssh")),
            ],
            config.Mounts);
        Assert.Equal(ShellKind.Pwsh, config.Shell);
        Assert.Equal(NetworkPreset.ClaudeApiOnly, config.Network);
        Assert.Equal(new EnvValue.Literal("1"), config.Environment["A"]);
        Assert.Equal(new EnvValue.File(Path.Combine(home, ".sbx", "token")), config.Environment["TOKEN"]);
        Assert.Equal(new EnvValue.Env("GH_TOKEN"), config.Environment["GH_TOKEN"]);
    }

    [Fact]
    public void DotIsTheProjectFolderEvenWhenTheConfigLivesElsewhere()
    {
        string elsewhere = WriteConfig("""{ "mounts": [ { "source": "." }, { "source": "~" } ] }""", Path.Combine(root, "configs", "ci.json"));

        var config = Load(elsewhere).Config;

        Assert.Equal(elsewhere, config.ConfigPath);
        Assert.Equal(project, config.Mounts[0].Source);
        Assert.Equal(home, config.Mounts[1].Source);
    }

    [Fact]
    public void OmittedKeysTakeTheDefaults()
    {
        WriteConfig("""{ "mounts": [ { "source": "." } ] }""");

        var config = Load().Config;

        Assert.Equal(MountMode.ReadOnly, config.Mounts[0].Mode);
        Assert.Equal(ShellKind.GitBash, config.Shell);
        Assert.Equal(NetworkPreset.None, config.Network);
        Assert.Empty(config.Environment);
    }

    [Fact]
    public void EmptyObjectHasNoMounts()
    {
        WriteConfig("{}");
        Assert.Empty(Load().Config.Mounts);
    }

    [Fact]
    public void DuplicateSourcesAreRejectedNamingTheDuplicate()
    {
        WriteConfig("""{ "mounts": [ { "source": "." }, { "source": "./", "mode": "rw" } ] }""");
        var e = Assert.Throws<ConfigException>(() => Load());
        Assert.Contains("duplicate", e.Message);
        Assert.Contains(project, e.Message);
    }

    [Fact]
    public void DuplicateTargetsAreRejectedNamingTheDuplicate()
    {
        Directory.CreateDirectory(Path.Combine(home, "a"));
        Directory.CreateDirectory(Path.Combine(home, "b"));
        WriteConfig("""
            { "mounts": [ { "source": "~/a", "target": "@profile/.ssh" }, { "source": "~/b", "target": "@profile/.SSH" } ] }
            """);
        var e = Assert.Throws<ConfigException>(() => Load());
        Assert.Contains("duplicate", e.Message);
        Assert.Contains("@profile/.SSH", e.Message);
    }

    [Theory]
    [InlineData("C:/somewhere")]
    [InlineData("@sessionx/a")]
    [InlineData("@session")]
    public void TargetUnderNeitherAliasWarnsAndKeepsTheMountAtItsRealPath(string target)
    {
        WriteConfig($$"""{ "mounts": [ { "source": ".", "target": "{{target}}" } ] }""");

        var (config, warnings) = Load();

        Assert.Equal([new Mount(project, MountMode.ReadOnly, null)], config.Mounts);
        var warning = Assert.Single(warnings);
        Assert.Contains(target, warning);
        Assert.DoesNotContain('\n', warning);
    }

    [Fact]
    public void SessionTargetIsRelativeToTheSessionFolderAndCoexistsWithTheSameProfileTarget()
    {
        Directory.CreateDirectory(Path.Combine(home, "a"));
        Directory.CreateDirectory(Path.Combine(home, "b"));
        WriteConfig("""
            { "mounts": [ { "source": "~/a", "target": "@session/a/b" }, { "source": "~/b", "target": "@profile/a/b" } ] }
            """);

        var (config, warnings) = Load();

        Assert.Empty(warnings);
        Assert.Equal(AliasPath.InSession(@"a\b"), config.Mounts[0].Target);
        Assert.Equal(AliasPath.InProfile(@"a\b"), config.Mounts[1].Target);
    }

    [Theory]
    [InlineData("@session/")]
    [InlineData("@session//")]
    [InlineData("@profile/")]
    public void TargetNamingNoPathIsRejected(string target)
    {
        WriteConfig($$"""{ "mounts": [ { "source": ".", "target": "{{target}}" } ] }""");
        var e = Assert.Throws<ConfigException>(() => Load());
        Assert.Contains(target, e.Message);
    }

    [Theory]
    [InlineData("@profile/../escape")]
    [InlineData("@profile/a/../../b")]
    [InlineData("@profile/..")]
    [InlineData("@session/../escape")]
    public void TargetContainingDotDotIsRejected(string target)
    {
        WriteConfig($$"""{ "mounts": [ { "source": ".", "target": "{{target}}" } ] }""");
        var e = Assert.Throws<ConfigException>(() => Load());
        Assert.Contains("..", e.Message);
    }

    [Theory]
    [InlineData("42")]
    [InlineData("""{ "file": "a", "env": "B" }""")]
    [InlineData("""{ "vault": "x" }""")]
    [InlineData("""{ "file": 3 }""")]
    [InlineData("null")]
    public void EnvironmentValueOfAnyOtherShapeIsRejectedNamingTheVariable(string value)
    {
        WriteConfig($$"""{ "environment": { "MY_VAR": {{value}} } }""");
        var e = Assert.Throws<ConfigException>(() => Load());
        Assert.Contains("MY_VAR", e.Message);
    }

    [Theory]
    [InlineData("@profile", SandboxAlias.Profile, "")]
    [InlineData("@session", SandboxAlias.Session, "")]
    [InlineData("@session/claude", SandboxAlias.Session, "claude")]
    [InlineData("@profile/x/y", SandboxAlias.Profile, @"x\y")]
    public void EnvironmentStringNamingAnAliasParsesToItsPath(string value, SandboxAlias alias, string relative)
    {
        WriteConfig($$"""{ "environment": { "MY_VAR": {{System.Text.Json.JsonSerializer.Serialize(value)}} } }""");
        Assert.Equal(new EnvValue.Alias(new AliasPath(alias, relative)), Load().Config.Environment["MY_VAR"]);
    }

    [Theory]
    [InlineData("x@session/a")]
    [InlineData("@sessionx")]
    [InlineData(@"@session\a")]
    public void EnvironmentStringNotStartingWithAnAliasStaysAsWritten(string value)
    {
        WriteConfig($$"""{ "environment": { "MY_VAR": {{System.Text.Json.JsonSerializer.Serialize(value)}} } }""");
        Assert.Equal(new EnvValue.Literal(value), Load().Config.Environment["MY_VAR"]);
    }

    [Theory]
    [InlineData("@session/../x")]
    [InlineData("@session/a;@session/b")]
    [InlineData("@profile/C:/x")]
    public void EnvironmentAliasWithDotDotSemicolonOrRootIsRejectedNamingTheVariable(string value)
    {
        WriteConfig($$"""{ "environment": { "MY_VAR": {{System.Text.Json.JsonSerializer.Serialize(value)}} } }""");
        var e = Assert.Throws<ConfigException>(() => Load());
        Assert.Contains("MY_VAR", e.Message);
    }

    [Fact]
    public void WorkaroundsParseKnownNamesOnce()
    {
        WriteConfig("""{ "workarounds": ["vs-unicode-output", "wait-named-pipe", "find-named-pipe", "vs-common-registry", "intel-z7", "claude-voice", "vs-unicode-output"] }""");
        var result = Load();
        Assert.Equal([Workaround.VsUnicodeOutput, Workaround.WaitNamedPipe, Workaround.FindNamedPipe, Workaround.VsCommonRegistry, Workaround.IntelZ7, Workaround.ClaudeVoice],
            result.Config.Workarounds);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void AnUnknownWorkaroundIsRejectedByName()
    {
        WriteConfig("""{ "workarounds": ["wait-named-pipe", "warp-drive"] }""");
        var e = Assert.Throws<ConfigException>(() => Load());
        Assert.Contains("warp-drive", e.Message);
    }

    [Fact]
    public void IntelZ7WorkaroundParses()
    {
        WriteConfig("""{ "workarounds": ["intel-z7"] }""");
        Assert.Equal([Workaround.IntelZ7], Load().Config.Workarounds);
    }

    [Fact]
    public void WorkaroundsOmittedAreEmpty()
    {
        WriteConfig("{}");
        Assert.Empty(Load().Config.Workarounds);
    }

    [Theory]
    [InlineData("\"wait-named-pipe\"")]
    [InlineData("[1]")]
    [InlineData("{}")]
    public void WorkaroundsNotAListOfStringsAreRejected(string value)
    {
        WriteConfig($$"""{ "workarounds": {{value}} }""");
        var e = Assert.Throws<ConfigException>(() => Load());
        Assert.Contains("workarounds", e.Message);
    }

    [Fact]
    public void InvalidJsonNamesThePosition()
    {
        WriteConfig("{\n  \"shell\": \"cmd\",\n  oops\n}");
        var e = Assert.Throws<ConfigException>(() => Load());
        Assert.Contains("invalid JSON", e.Message);
        Assert.Contains("line 3", e.Message);
        Assert.DoesNotContain('\n', e.Message);
    }

    [Fact]
    public void UnknownKeysAreIgnored()
    {
        WriteConfig("""{ "shell": "cmd", "extra": { "a": 1 }, "mounts": [ { "source": ".", "comment": "x" } ] }""");
        var config = Load().Config;
        Assert.Equal(ShellKind.Cmd, config.Shell);
        Assert.Single(config.Mounts);
    }

    [Theory]
    [InlineData("""{ "shell": "zsh" }""", "zsh")]
    [InlineData("""{ "network": "intranet" }""", "intranet")]
    [InlineData("""{ "mounts": [ { "source": ".", "mode": "rwx" } ] }""", "rwx")]
    [InlineData("""{ "mounts": [ { "mode": "rw" } ] }""", "source")]
    [InlineData("""{ "mounts": {} }""", "mounts")]
    [InlineData("""[]""", "object")]
    public void InvalidValuesAreRejectedNamingTheKey(string json, string named)
    {
        WriteConfig(json);
        var e = Assert.Throws<ConfigException>(() => Load());
        Assert.Contains(named, e.Message);
    }

    [Fact]
    public void MissingMountSourceIsRejectedNamingTheMount()
    {
        WriteConfig("""{ "mounts": [ { "source": "~/nope" } ] }""");
        var e = Assert.Throws<ConfigException>(() => Load());
        Assert.Contains("~/nope", e.Message);
        Assert.Contains("does not exist", e.Message);
    }

    [Fact]
    public void MissingConfigFileIsRefusedPointingToInitAndConfigOption()
    {
        var e = Assert.Throws<ConfigException>(() => Load());
        Assert.Contains("sbx init", e.Message);
        Assert.Contains("--config", e.Message);
    }

    [Fact]
    public void LaunchCommandStringIsKeptAsIs()
    {
        WriteConfig("""{ "command": "claude --resume" }""");
        Assert.Equal("claude --resume", Load().Config.Command);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "command": "" }""")]
    [InlineData("""{ "command": "  \t " }""")]
    public void LaunchCommandOmittedEmptyOrWhitespaceIsNone(string json)
    {
        WriteConfig(json);
        Assert.Null(Load().Config.Command);
    }

    [Theory]
    [InlineData("""{ "command": 3 }""")]
    [InlineData("""{ "command": ["claude"] }""")]
    public void LaunchCommandNotAStringIsRejectedNamingTheKey(string json)
    {
        WriteConfig(json);
        var e = Assert.Throws<ConfigException>(() => Load());
        Assert.Contains("`command`", e.Message);
    }
}
