using System.Diagnostics;
using System.Text.Json.Nodes;
using Sbx.Engine;

namespace Sbx.Engine.Tests.Profiles;

/// <summary>E75: the Claude settings file carrying the sandbox tag for Claude Code's status line (spec, Claude Code status line).</summary>
[Trait("Category", "integration")]
public sealed class ClaudeSettingsTests : IDisposable
{
    const string Tag = "printf '(sbx:%s) ' \"$SBX_SANDBOX\"";

    readonly string root = Directory.CreateTempSubdirectory("sbx-claudesettings-").FullName;
    readonly ProfilePaths profile;
    readonly string userSettings, written;
    readonly List<string> warnings = [];

    public ClaudeSettingsTests()
    {
        profile = ProfilePaths.For(Path.Combine(root, "profile"));
        foreach (string folder in profile.StandardFolders) Directory.CreateDirectory(folder);
        userSettings = Path.Combine(profile.ClaudeConfig, "settings.json");
        written = Path.Combine(profile.LocalAppData, "sbx", "claude-settings.json");
    }

    public void Dispose() => TempTree.Delete(root);

    string? Write() => ClaudeSettings.Write(profile, warnings.Add);

    /// <summary>The written file's <c>statusLine</c>, after checking it's the file's only key.</summary>
    JsonNode StatusLine()
    {
        var file = JsonNode.Parse(File.ReadAllText(written))!.AsObject();
        Assert.Equal(["statusLine"], file.Select(p => p.Key));
        return file["statusLine"]!;
    }

    [Fact]
    public void TheTagCommandIsTheSpecs() => Assert.Equal(Tag, ClaudeSettings.TagCommand);

    [Fact]
    public void NoUserFileGivesTheTagCommandAlone()
    {
        Assert.Equal(written, Write());
        Assert.Equal("command", (string?)StatusLine()["type"]);
        Assert.Equal(Tag, (string?)StatusLine()["command"]);
        Assert.Empty(warnings);
        Assert.False(File.Exists(userSettings));
    }

    [Fact]
    public void NoUserStatusLineGivesTheTagCommandAloneAndNoOtherKey()
    {
        File.WriteAllText(userSettings, """{ "model": "opus", "permissions": { "allow": ["Bash(ls)"] } }""");
        Assert.Equal(written, Write());
        Assert.Equal(Tag, (string?)StatusLine()["command"]);
        Assert.Empty(warnings);
    }

    [Fact]
    public void AUserCommandRunsAfterTheTagWithItsOtherKeysKeptAndTheUserFileUntouched()
    {
        const string content = """{ "statusLine": { "type": "command", "command": "~/line.sh", "padding": 2 } }""";
        File.WriteAllText(userSettings, content);
        Assert.Equal(written, Write());
        Assert.Equal(Tag + "; ~/line.sh", (string?)StatusLine()["command"]);
        Assert.Equal(2, (int?)StatusLine()["padding"]);
        Assert.Equal(content, File.ReadAllText(userSettings));
        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData("printf '(sbx:%s) ' \"$SBX_SANDBOX\"; ~/line.sh")]
    [InlineData("printf '(sbx:%s) ' \"$SBX_SANDBOX\"")]
    public void ACommandTaggedByAnEarlierSbxIsCopiedAsIs(string command)
    {
        File.WriteAllText(userSettings, new JsonObject { ["statusLine"] = new JsonObject { ["type"] = "command", ["command"] = command } }.ToJsonString());
        Assert.Equal(written, Write());
        Assert.Equal(command, (string?)StatusLine()["command"]);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "statusLine": { "type": "command" } }""")]
    [InlineData("""{ "statusLine": "nope" }""")]
    [InlineData("[]")]
    public void UnusableUserContentGivesTheTagCommandAloneWithAWarning(string content)
    {
        File.WriteAllText(userSettings, content);
        Assert.Equal(written, Write());
        Assert.Equal(Tag, (string?)StatusLine()["command"]);
        Assert.Single(warnings);
        Assert.Equal(content, File.ReadAllText(userSettings));
    }

    [Fact]
    public void ALaterStartReplacesTheFile()
    {
        File.WriteAllText(userSettings, """{ "statusLine": { "type": "command", "command": "one" } }""");
        Write();
        File.WriteAllText(userSettings, """{ "statusLine": { "type": "command", "command": "two" } }""");
        Assert.Equal(written, Write());
        Assert.Equal(Tag + "; two", (string?)StatusLine()["command"]);
        Assert.False(File.Exists(written + ".sbx-tmp"));
    }

    [Fact]
    public void AJunctionedClaudeFolderIsReadThroughAndLeftByteForByte()
    {
        string host = Directory.CreateDirectory(Path.Combine(root, "host-claude")).FullName;
        string hostSettings = Path.Combine(host, "settings.json");
        const string content = """{ "statusLine": { "type": "command", "command": "~/line.sh" } }""";
        File.WriteAllText(hostSettings, content);
        var before = File.GetLastWriteTimeUtc(hostSettings);
        Directory.Delete(profile.ClaudeConfig);
        ReparsePoints.CreateJunction(profile.ClaudeConfig, host);

        Assert.Equal(written, Write());

        Assert.Equal(Tag + "; ~/line.sh", (string?)StatusLine()["command"]);
        Assert.Equal(content, File.ReadAllText(hostSettings));
        Assert.Equal(before, File.GetLastWriteTimeUtc(hostSettings));
        Assert.Equal(["settings.json"], Directory.GetFileSystemEntries(host).Select(Path.GetFileName));
    }

    [Fact]
    public void AJunctionOnTheWayToTheFileSkipsTheWriteWithAWarning()
    {
        string host = Directory.CreateDirectory(Path.Combine(root, "host-local")).FullName;
        TempTree.Delete(profile.LocalAppData);
        ReparsePoints.CreateJunction(profile.LocalAppData, host);

        Assert.Null(Write());

        Assert.Single(warnings);
        Assert.Empty(Directory.GetFileSystemEntries(host));
    }

    [Fact]
    public void AHardlinkedFileSkipsTheWriteWithAWarning()
    {
        string host = Path.Combine(root, "host-settings.json");
        File.WriteAllText(host, "{}");
        Directory.CreateDirectory(Path.GetDirectoryName(written)!);
        FileLinks.CreateHardLink(written, host);

        Assert.Null(Write());

        Assert.Single(warnings);
        Assert.Equal("{}", File.ReadAllText(host));
    }

    [Fact]
    public void AFailedWriteIsSkippedWithAWarning()
    {
        Directory.CreateDirectory(written);   // a folder where the file goes: the rename fails

        Assert.Null(Write());

        Assert.Single(warnings);
    }

    [Fact]
    public void TheTagCommandPrintsTheTagBeforeTheUsersLine()
    {
        string bash = RepoBundle.Bash;
        if (!File.Exists(bash)) Assert.Skip($"no bundle at {bash} — run tools/build_bundle.py");
        var start = new ProcessStartInfo(bash) { RedirectStandardOutput = true, UseShellExecute = false };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(ClaudeSettings.TagCommand + "; echo line");
        start.Environment["SBX_SANDBOX"] = @"C:\code\$app (ci.json)";
        using var p = Process.Start(start)!;
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.Equal(@"(sbx:C:\code\$app (ci.json)) line", output.TrimEnd());
    }
}
