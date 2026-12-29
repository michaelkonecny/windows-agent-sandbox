using Sbx.Engine;

namespace Sbx.Engine.Tests.Config;

public sealed class ConfigDocumentTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("sbx-configdoc-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void EditsSaveWithTwoSpaceIndentKeepUnknownKeysAndReloadEqual()
    {
        string path = Path.Combine(root, "config.json");
        File.WriteAllText(path, """
            {"mounts":[{"source":".","mode":"rw","note":"keep me"},{"source":"~/x"}],
             "shell":"git-bash","network":"none","environment":{"A":"1"},"custom":{"k":[1,2]}}
            """);

        var doc = ConfigDocument.Open(path);
        Assert.Equal(ShellKind.GitBash, doc.Shell);
        Assert.Equal(2, doc.Mounts.Count);

        doc.Shell = ShellKind.Pwsh;
        doc.Network = NetworkPreset.ClaudeApiOnly;
        doc.AddMount(new ConfigMount("~/.ssh", MountMode.ReadOnly, "@profile/.ssh"));
        doc.RemoveMount(1);
        doc.SetMountMode(0, MountMode.ReadOnly);
        doc.SetVariable("TOKEN", new EnvValue.File("~/.sbx/token"));
        doc.SetVariable("GH", new EnvValue.Env("GH_TOKEN"));
        doc.RemoveVariable("A");
        doc.Save();

        string text = File.ReadAllText(path);
        Assert.Contains("\n  \"mounts\": [", text.ReplaceLineEndings("\n"));
        Assert.Contains("\"custom\"", text);
        Assert.Contains("\"note\": \"keep me\"", text);

        var reloaded = ConfigDocument.Open(path);
        Assert.Equal(ShellKind.Pwsh, reloaded.Shell);
        Assert.Equal(NetworkPreset.ClaudeApiOnly, reloaded.Network);
        Assert.Equal(
            [new ConfigMount(".", MountMode.ReadOnly, null), new ConfigMount("~/.ssh", MountMode.ReadOnly, "@profile/.ssh")],
            reloaded.Mounts);
        Assert.Equal(
            [new KeyValuePair<string, EnvValue>("TOKEN", new EnvValue.File("~/.sbx/token")), new("GH", new EnvValue.Env("GH_TOKEN"))],
            reloaded.Environment);
    }

    [Fact]
    public void DefaultsShowWhenKeysAreMissing()
    {
        string path = Path.Combine(root, "c.json");
        File.WriteAllText(path, "{}");
        var doc = ConfigDocument.Open(path);
        Assert.Equal(ShellKind.GitBash, doc.Shell);
        Assert.Equal(NetworkPreset.None, doc.Network);
        Assert.Empty(doc.Mounts);
        Assert.Empty(doc.Environment);
    }

    [Fact]
    public void OpeningInvalidJsonThrowsConfigException()
    {
        string path = Path.Combine(root, "bad.json");
        File.WriteAllText(path, "{ nope");
        Assert.Throws<ConfigException>(() => ConfigDocument.Open(path));
    }

    [Fact]
    public void CommandReadsSavesAndRemovesTheKeyKeepingUnknownKeys()
    {
        string path = Path.Combine(root, "config.json");
        File.WriteAllText(path, """{"command":"claude","custom":1}""");

        var doc = ConfigDocument.Open(path);
        Assert.Equal("claude", doc.Command);

        doc.Command = "claude --resume";
        doc.Save();
        Assert.Equal("claude --resume", ConfigDocument.Open(path).Command);
        Assert.Contains("\"custom\"", File.ReadAllText(path));

        doc.Command = "";
        doc.Save();
        Assert.Equal("", ConfigDocument.Open(path).Command);
        Assert.DoesNotContain("\"command\"", File.ReadAllText(path));
        Assert.Contains("\"custom\"", File.ReadAllText(path));
    }

    [Fact]
    public void WorkaroundsReadSaveInTheListedOrderAndRemoveTheKeyKeepingUnknownKeys()
    {
        string path = Path.Combine(root, "config.json");
        File.WriteAllText(path, """{"workarounds":["claude-voice","wait-named-pipe"],"custom":1}""");

        var doc = ConfigDocument.Open(path);
        Assert.Equal([Workaround.ClaudeVoice, Workaround.WaitNamedPipe], doc.Workarounds);

        doc.Workarounds = [Workaround.ClaudeVoice, Workaround.IntelZ7, Workaround.WaitNamedPipe];
        doc.Save();
        Assert.Contains("\"workarounds\": [\n    \"wait-named-pipe\",\n    \"intel-z7\",\n    \"claude-voice\"\n  ]", File.ReadAllText(path).ReplaceLineEndings("\n"));
        Assert.Equal([Workaround.WaitNamedPipe, Workaround.IntelZ7, Workaround.ClaudeVoice], ConfigDocument.Open(path).Workarounds);
        Assert.Contains("\"custom\"", File.ReadAllText(path));

        doc.Workarounds = [];
        doc.Save();
        Assert.Empty(ConfigDocument.Open(path).Workarounds);
        Assert.DoesNotContain("\"workarounds\"", File.ReadAllText(path));
        Assert.Contains("\"custom\"", File.ReadAllText(path));
    }

    [Fact]
    public void WorkaroundsAbsentReadAsNone()
    {
        string path = Path.Combine(root, "config.json");
        File.WriteAllText(path, "{}");
        Assert.Empty(ConfigDocument.Open(path).Workarounds);
    }
}
