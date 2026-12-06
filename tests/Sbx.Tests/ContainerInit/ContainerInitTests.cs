using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;

namespace Sbx.Tests.ContainerInitTests;

public sealed class ContainerInitTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("sbx-init-").FullName;
    static string SbxExe => Path.Combine(AppContext.BaseDirectory, "sbx.exe");

    public void Dispose() => Directory.Delete(root, recursive: true);

    static (int Code, string Stdout, string Stderr) RunInit(string shellCommandLine, string? tmp = null)
    {
        var psi = new ProcessStartInfo(SbxExe, $"{ContainerInitCommand.Verb} -- {shellCommandLine}")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        };
        if (tmp is not null) { psi.Environment["TMP"] = tmp; psi.Environment["TEMP"] = tmp; }
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output, err.Result);
    }

    [Fact]
    [Trait("Category", "integration")]
    public void CreatesTheTempFolderWhenMissingThenRunsTheCommandLineAndPassesItsExitCode()
    {
        string tmp = Path.Combine(root, "AC", "Temp");
        var (code, stdout, _) = RunInit("cmd.exe /d /c \"if exist \"%TMP%\\\" (echo present& exit 4) else (exit 5)\"", tmp);

        Assert.Equal(4, code);
        Assert.Contains("present", stdout);
        Assert.True(Directory.Exists(tmp));
    }

    [Fact]
    [Trait("Category", "integration")]
    public void QuotedProgramPathsAndArgumentsPassThroughVerbatim()
    {
        var (code, stdout, _) = RunInit($"\"{Environment.SystemDirectory}\\cmd.exe\" /d /c echo \"a  b\"& exit 0");
        Assert.Equal(0, code);
        Assert.Contains("\"a  b\"", stdout);
    }

    [Fact]
    [Trait("Category", "integration")]
    public void OwnFailureExitsWith125AndOneLineOnStderr()
    {
        var (code, _, stderr) = RunInit(@"""C:\nope\missing.exe"" --flag");
        Assert.Equal(125, code);
        Assert.Single(stderr.Trim().Split('\n'));
        Assert.Contains("missing.exe", stderr);
    }

    [Fact]
    public void DispatchHappensBeforeAnyEngineCodeLoads()
    {
        var alc = new IsolatedContext(AppContext.BaseDirectory);
        try
        {
            var asm = alc.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, "sbx.dll"));
            var dispatch = asm.GetType("Sbx.Program")!.GetMethod("Dispatch", BindingFlags.NonPublic | BindingFlags.Static)!;
            int code = (int)dispatch.Invoke(null, [new[] { ContainerInitCommand.Verb }, $"sbx.exe {ContainerInitCommand.Verb} -- cmd.exe /d /c exit 9"])!;

            Assert.Equal(9, code);
            Assert.Contains(alc.Assemblies, a => a.GetName().Name == "sbx");
            Assert.DoesNotContain(alc.Assemblies, a => a.GetName().Name == "Sbx.Engine");
        }
        finally { alc.Unload(); }
    }

    [Fact]
    public void VerbMatchesTheOneTheEngineWritesIntoContainerCommandLines() =>
        Assert.Equal(Sbx.Engine.ContainerSpecBuilder.ContainerInitVerb, ContainerInitCommand.Verb);

    [Theory]
    [InlineData(@"""C:\a b\x.exe"" --login", @"C:\a b\x.exe", "--login")]
    [InlineData(@"cmd.exe /d /c exit 3", "cmd.exe", "/d /c exit 3")]
    [InlineData(@"""C:\x.exe""", @"C:\x.exe", "")]
    public void SplitTakesTheFirstTokenAsTheProgram(string line, string file, string args) =>
        Assert.Equal((file, args), ContainerInitCommand.Split(line));

    sealed class IsolatedContext(string dir) : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            string path = Path.Combine(dir, name.Name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }
}
