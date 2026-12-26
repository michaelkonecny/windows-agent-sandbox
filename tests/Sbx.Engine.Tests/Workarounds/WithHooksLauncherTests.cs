using System.Diagnostics;

namespace Sbx.Engine.Tests.Workarounds;

/// <summary>E106: the built <c>with-hooks.exe</c> on the host (specs/workarounds/claude-voice/spec.md) — finding the program,
/// arguments, exit codes. On the host the DLL loads and installs nothing (not an AppContainer).</summary>
[Trait("Category", "integration")]
public sealed class WithHooksLauncherTests : IDisposable
{
    /// <summary>The stand-in Claude beside the test assembly: prints each argument as ARG[&lt;arg&gt;].</summary>
    static readonly string Echo = Path.Combine(AppContext.BaseDirectory, "claude.exe");

    readonly string temp = Directory.CreateTempSubdirectory("sbx-withhooks-").FullName;

    public void Dispose() => TempTree.Delete(temp);

    static (int Code, string[] Out, string Err) Run(string? path, params string[] args)
    {
        if (!File.Exists(RepoBundle.WithHooks)) Assert.Skip($"no launcher at {RepoBundle.WithHooks} — run tools/build_workaround_hooks.py");
        var start = new ProcessStartInfo(RepoBundle.WithHooks) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string a in args) start.ArgumentList.Add(a);
        if (path is not null) start.Environment["PATH"] = path;
        using var p = Process.Start(start)!;
        var err = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries), err.Result);
    }

    static string PathWith(string folder) => $"{folder};{Environment.GetEnvironmentVariable("PATH")}";

    [Fact]
    public void ABareNameIsFoundOnPathWithExeAppendedAndGetsTheArgumentsIntact()
    {
        var (code, output, _) = Run(PathWith(AppContext.BaseDirectory), "claude", "a b", "q\"uote", @"trail\", "");
        Assert.Equal(0, code);
        Assert.Equal(["ARG[a b]", "ARG[q\"uote]", @"ARG[trail\]", "ARG[]"], output);
    }

    [Fact]
    public void AFullPathWithoutExeGetsItAppended()   // git-bash's `type -p claude` drops the .exe
    {
        var (code, output, _) = Run(null, Path.ChangeExtension(Echo, null), "x");
        Assert.Equal(0, code);
        Assert.Equal(["ARG[x]"], output);
    }

    [Fact]
    public void TheChildsExitCodeIsPassedThrough()
    {
        Assert.Equal(7, Run(null, @"C:\Windows\System32\cmd.exe", "/c", "exit 7").Code);
        Assert.Equal(7, Run(null, "cmd", "/c", "exit 7").Code);
    }

    [Fact]
    public void AMissingProgramFailsWith127()
    {
        var (code, output, err) = Run(temp, "no-such-program-sbx");
        Assert.Equal(127, code);
        Assert.Empty(output);
        Assert.Equal("with-hooks: no-such-program-sbx: not found", err.Trim());
    }

    [Fact]
    public void ACmdFileRunsAsIs()
    {
        string script = Path.Combine(temp, "t.cmd");
        File.WriteAllText(script, "@echo CMD[%1]\r\n@exit /b 3\r\n");
        var (code, output, _) = Run(null, script, "x");
        Assert.Equal(3, code);
        Assert.Equal(["CMD[x]"], output);
    }
}
