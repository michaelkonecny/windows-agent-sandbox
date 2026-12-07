using System.Diagnostics;
using System.Text.Json.Nodes;
using Sbx.Engine;

namespace Sbx.Engine.Tests.Profiles;

/// <summary>E75: the sandbox tag in Claude Code's status line (spec, Claude Code status line).</summary>
[Trait("Category", "integration")]
public sealed class ClaudeStatusLineTests : IDisposable
{
    const string Tag = "printf '(sbx:%s) ' \"$SBX_SANDBOX\"";

    readonly string root = Directory.CreateTempSubdirectory("sbx-statusline-").FullName;
    readonly ProfilePaths profile;
    readonly string settings;

    public ClaudeStatusLineTests()
    {
        profile = ProfilePaths.For(Path.Combine(root, "profile"));
        Directory.CreateDirectory(profile.ClaudeConfig);
        settings = Path.Combine(profile.ClaudeConfig, "settings.json");
    }

    public void Dispose() => TempTree.Delete(root);

    JsonNode Settings() => JsonNode.Parse(File.ReadAllText(settings))!;

    [Fact]
    public void TheTagCommandIsTheSpecs() => Assert.Equal(Tag, ClaudeStatusLine.TagCommand);

    [Fact]
    public void NoFileGetsOneWithTheTagCommand()
    {
        Directory.Delete(profile.ClaudeConfig);
        Assert.Null(ClaudeStatusLine.Ensure(profile));
        Assert.Equal("command", (string?)Settings()["statusLine"]!["type"]);
        Assert.Equal(Tag, (string?)Settings()["statusLine"]!["command"]);
    }

    [Fact]
    public void NoStatusLineIsAddedAndOtherKeysKept()
    {
        File.WriteAllText(settings, """{ "model": "opus", "permissions": { "allow": ["Bash(ls)"] } }""");
        Assert.Null(ClaudeStatusLine.Ensure(profile));
        var s = Settings();
        Assert.Equal(Tag, (string?)s["statusLine"]!["command"]);
        Assert.Equal("opus", (string?)s["model"]);
        Assert.Equal("Bash(ls)", (string?)s["permissions"]!["allow"]![0]);
    }

    [Fact]
    public void AUserCommandRunsAfterTheTagWithItsOtherKeysKept()
    {
        File.WriteAllText(settings, """{ "statusLine": { "type": "command", "command": "~/line.sh", "padding": 2 } }""");
        Assert.Null(ClaudeStatusLine.Ensure(profile));
        var line = Settings()["statusLine"]!;
        Assert.Equal(Tag + "; ~/line.sh", (string?)line["command"]);
        Assert.Equal(2, (int?)line["padding"]);
    }

    [Theory]
    [InlineData("""{ "statusLine": { "type": "command", "command": "printf '(sbx:%s) ' \"$SBX_SANDBOX\"; ~/line.sh" } }""")]
    [InlineData("""{"statusLine":{"type":"command","command":"printf '(sbx:%s) ' \"$SBX_SANDBOX\""}}""")]
    public void AnAlreadyTaggedFileIsLeftByteForByte(string content)
    {
        File.WriteAllText(settings, content);
        var before = File.GetLastWriteTimeUtc(settings);
        Assert.Null(ClaudeStatusLine.Ensure(profile));
        Assert.Equal(content, File.ReadAllText(settings));
        Assert.Equal(before, File.GetLastWriteTimeUtc(settings));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "statusLine": { "type": "command" } }""")]
    [InlineData("""{ "statusLine": "nope" }""")]
    [InlineData("[]")]
    public void UnusableContentIsLeftWithAWarning(string content)
    {
        File.WriteAllText(settings, content);
        Assert.NotNull(ClaudeStatusLine.Ensure(profile));
        Assert.Equal(content, File.ReadAllText(settings));
    }

    [Fact]
    public void AHardlinkedFileIsLeftWithAWarning()
    {
        string host = Path.Combine(root, "host-settings.json");
        File.WriteAllText(host, "{}");
        FileLinks.CreateHardLink(settings, host);
        Assert.NotNull(ClaudeStatusLine.Ensure(profile));
        Assert.Equal("{}", File.ReadAllText(host));
    }

    [Fact]
    public void AJunctionedClaudeFolderIsLeftWithAWarning()
    {
        string host = Directory.CreateDirectory(Path.Combine(root, "host-claude")).FullName;
        Directory.Delete(profile.ClaudeConfig);
        ReparsePoints.CreateJunction(profile.ClaudeConfig, host);
        Assert.NotNull(ClaudeStatusLine.Ensure(profile));
        Assert.Empty(Directory.GetFileSystemEntries(host));
    }

    [Fact]
    public void TheTagCommandPrintsTheTagBeforeTheUsersLine()
    {
        string bash = RepoBash();
        if (!File.Exists(bash)) Assert.Skip($"no bundle at {bash} — run tools/build_bundle.py");
        var start = new ProcessStartInfo(bash) { RedirectStandardOutput = true, UseShellExecute = false };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(ClaudeStatusLine.TagCommand + "; echo line");
        start.Environment["SBX_SANDBOX"] = @"C:\code\$app (ci.json)";
        using var p = Process.Start(start)!;
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.Equal(@"(sbx:C:\code\$app (ci.json)) line", output.TrimEnd());
    }

    static string RepoBash()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "sbx.slnx"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? "", "artifacts", "bundle", "git", "usr", "bin", "bash.exe");
    }
}
