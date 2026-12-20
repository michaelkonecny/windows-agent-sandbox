using Sbx.Engine;

namespace Sbx.Engine.Tests.Config;

/// <summary>E99: <c>settings.json</c> in the data folder (spec, User settings).</summary>
[Trait("Category", "integration")]
public sealed class UserSettingsTests : IDisposable
{
    readonly DataFolder data = new(Directory.CreateTempSubdirectory("sbx-settings-").FullName);

    public void Dispose() => TempTree.Delete(data.Root);

    void Write(string json) => File.WriteAllText(data.Settings, json);

    [Fact]
    public void NoFileMeansNoCommand() => Assert.Null(UserSettings.Load(data).Command);

    [Fact]
    public void CommandStringIsKeptAndUnknownKeysAreIgnored()
    {
        Write("""{ "command": "claude --resume", "later": { "x": 1 } }""");
        Assert.Equal("claude --resume", UserSettings.Load(data).Command);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "command": "" }""")]
    [InlineData("""{ "command": "   " }""")]
    public void EmptyOrWhitespaceCommandIsNone(string json)
    {
        Write(json);
        Assert.Null(UserSettings.Load(data).Command);
    }

    [Fact]
    public void InvalidJsonNamesTheFileAndThePosition()
    {
        Write("{\n  \"command\": nope\n}");
        var e = Assert.Throws<ConfigException>(() => UserSettings.Load(data));
        Assert.StartsWith($"settings file {data.Settings}:", e.Message);
        Assert.Contains("line 2", e.Message);
    }

    [Theory]
    [InlineData("""{ "command": 1 }""")]
    [InlineData("""{ "command": ["claude"] }""")]
    public void CommandNotAStringNamesTheFileAndTheKey(string json)
    {
        Write(json);
        var e = Assert.Throws<ConfigException>(() => UserSettings.Load(data));
        Assert.StartsWith($"settings file {data.Settings}:", e.Message);
        Assert.Contains("`command`", e.Message);
    }

    [Fact]
    public void TopLevelNotAnObjectIsRefusedNamingTheFile()
    {
        Write("[]");
        var e = Assert.Throws<ConfigException>(() => UserSettings.Load(data));
        Assert.StartsWith($"settings file {data.Settings}:", e.Message);
    }

    [Fact]
    public void DocumentWithoutAFileIsEmptyAndSavingCreatesItWithTwoSpaceIndent()
    {
        var doc = SettingsDocument.Open(data);
        Assert.Equal(data.Settings, doc.Path);
        Assert.Equal("", doc.Command);

        doc.Command = "claude";
        doc.Save();

        Assert.Contains("\n  \"command\": \"claude\"", File.ReadAllText(data.Settings).ReplaceLineEndings("\n"));
        Assert.Equal("claude", UserSettings.Load(data).Command);
    }

    [Fact]
    public void DocumentKeepsOtherKeysAndEmptyRemovesTheCommand()
    {
        Write("""{ "command": "claude", "later": 1 }""");

        var doc = SettingsDocument.Open(data);
        Assert.Equal("claude", doc.Command);
        doc.Command = "";
        doc.Save();

        string text = File.ReadAllText(data.Settings);
        Assert.DoesNotContain("\"command\"", text);
        Assert.Contains("\"later\": 1", text);
    }

    [Fact]
    public void DocumentOverInvalidJsonThrowsConfigException()
    {
        Write("{ nope");
        Assert.Throws<ConfigException>(() => SettingsDocument.Open(data));
    }
}
