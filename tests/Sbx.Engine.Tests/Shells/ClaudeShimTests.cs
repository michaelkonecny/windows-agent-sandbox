using System.Diagnostics;
using Sbx.Engine;

namespace Sbx.Engine.Tests.Shells;

/// <summary>E77: <c>shims\claude</c>, the git-bash <c>claude</c> that passes the Claude settings file (spec, Claude Code status line).</summary>
[Trait("Category", "integration")]
public sealed class ClaudeShimTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("sbx-claudeshim-").FullName;
    readonly string fake;

    public ClaudeShimTests()
    {
        fake = Directory.CreateDirectory(Path.Combine(root, "fake dir")).FullName;
        File.WriteAllText(Path.Combine(fake, "claude"), "#!/bin/bash\nfor a in \"$@\"; do echo \"ARG[$a]\"; done\nIFS= read -r line; echo \"STDIN[$line]\"\n");   // builtins only: PATH holds just the shim and this folder
        File.WriteAllText(Path.Combine(fake, "launcher"), "#!/bin/bash\nfor a in \"$@\"; do echo \"LAUNCHER[$a]\"; done\nIFS= read -r line; echo \"STDIN[$line]\"\n");
    }

    public void Dispose() => TempTree.Delete(root);

    static string Shim => Path.Combine(RepoBundle.Shims, "claude");

    (int Code, string[] Out, string Err) Run(string path, string? settings, string? launcher = null)
    {
        if (!File.Exists(RepoBundle.Bash)) Assert.Skip($"no bundle at {RepoBundle.Bash} — run tools/build_bundle.py");
        var start = new ProcessStartInfo(RepoBundle.Bash)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            StandardInputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false),   // no BOM ahead of the typed text
        };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("claude -c 'a b'");
        start.Environment["PATH"] = path;
        start.Environment.Remove("SBX_CLAUDE_SETTINGS");
        if (settings is not null) start.Environment["SBX_CLAUDE_SETTINGS"] = settings;
        start.Environment.Remove("SBX_CLAUDE_LAUNCHER");
        if (launcher is not null) start.Environment["SBX_CLAUDE_LAUNCHER"] = launcher;
        using var p = Process.Start(start)!;
        p.StandardInput.Write("typed");   // claude must get the shim's stdin — Claude Code needs the terminal there
        p.StandardInput.Close();
        var err = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output.Split('\n', StringSplitOptions.RemoveEmptyEntries), err.Result);
    }

    [Fact]
    public void WithTheVariableTheSettingsGoInFrontOfTheUsersArguments()
    {
        var (code, output, _) = Run($"{RepoBundle.Shims};{fake}", @"C:\x y\claude-settings.json");
        Assert.Equal(0, code);
        Assert.Equal(["ARG[--settings]", @"ARG[C:\x y\claude-settings.json]", "ARG[-c]", "ARG[a b]", "STDIN[typed]"], output);
    }

    [Fact]
    public void WithoutTheVariableOnlyTheUsersArguments()
    {
        var (code, output, _) = Run($"{RepoBundle.Shims};{fake}", null);
        Assert.Equal(0, code);
        Assert.Equal(["ARG[-c]", "ARG[a b]", "STDIN[typed]"], output);
    }

    [Fact]
    public void WithTheLauncherVariableTheLauncherGetsClaudesPathFirst()
    {
        var (code, output, _) = Run($"{RepoBundle.Shims};{fake}", @"C:\x y\claude-settings.json", Path.Combine(fake, "launcher"));
        Assert.Equal(0, code);
        Assert.Equal(5, output.Length - 1);
        Assert.Matches(@"^LAUNCHER\[.*/fake dir/claude\]$", output[0]);   // bash's path; MSYS converts it for a native launcher
        Assert.Equal(["LAUNCHER[--settings]", @"LAUNCHER[C:\x y\claude-settings.json]", "LAUNCHER[-c]", "LAUNCHER[a b]", "STDIN[typed]"], output[1..]);
    }

    [Fact]
    public void NoOtherClaudeOnPathFailsWith127()
    {
        var (code, output, err) = Run(RepoBundle.Shims, @"C:\s.json");
        Assert.Equal(127, code);
        Assert.Empty(output);
        Assert.Contains("claude", err);
    }

    [Fact]
    public void TheScriptHasNoCarriageReturn() => Assert.DoesNotContain((byte)'\r', File.ReadAllBytes(Shim));
}
