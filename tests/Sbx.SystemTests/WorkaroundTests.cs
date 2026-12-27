using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Sbx.SystemTests;

/// <summary>S92, S93: workaround <c>wait-named-pipe</c> in modern .NET — owner-only pipes between two processes of one sandbox.</summary>
public sealed class WorkaroundTests(SystemSuite suite) : SystemTest(suite)
{
    [Fact]
    public void S92_WaitNamedPipeLetsACurrentUserOnlyPipeConnectInModernDotNet()
    {
        Suite.Require();
        string probe = Suite.PipeProbe;
        foreach (bool on in new[] { true, false })
        {
            string output = Run(probe, on ? "pipe-on" : "pipe-off", on, $"\"{probe}\"");
            Assert.Contains(on ? "PIPE[ok]" : "PIPE[denied]", output);
        }
    }

    [Fact]
    public void S93_WaitNamedPipeLetsRoslynOpenASolution()
    {
        Suite.Require();
        string probe = Suite.RoslynProbe;
        foreach (bool on in new[] { true, false })
        {
            string output = Run(probe, on ? "roslyn-on" : "roslyn-off", on, $"\"{probe}\" fixture.slnx", WriteRestoredSolution);
            if (on)
            {
                var ok = Regex.Match(output, @"ROSLYN\[ok,1,(\d+)\]");
                Assert.True(ok.Success, output);
                Assert.True(int.Parse(ok.Groups[1].Value) > 0, output);
            }
            else
            {
                Assert.Contains("ROSLYN[err]", output);
                Assert.Contains("unable to connect to it's pipe", output);   // Roslyn's own wording
            }
        }
    }

    /// <summary>A cmd session in a new project, the probe's folder mounted <c>ro</c>, the workaround on or off; its stdout, VT stripped.</summary>
    string Run(string probe, string stem, bool on, string line, Action<string>? prepare = null)
    {
        string project = NewProject(stem);
        prepare?.Invoke(project);
        SystemSuite.Configure(project, "cmd", moreMounts: new JsonArray(new JsonObject { ["source"] = Path.GetDirectoryName(probe), ["mode"] = "ro" }),
            workarounds: on ? ["wait-named-pipe"] : []);
        return Vt.Strip(Sbx.Session(new Shell("cmd"), project, [line]).ExpectCode(0).Stdout);
    }

    /// <summary>A one-project console solution, restored on the host: the sandbox has no network and no NuGet cache.</summary>
    static void WriteRestoredSolution(string project)
    {
        string app = Directory.CreateDirectory(Path.Combine(project, "app")).FullName;
        File.WriteAllText(Path.Combine(app, "app.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>" +
            "<ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(app, "Program.cs"), "Console.WriteLine(\"hello\");\n");
        File.WriteAllText(Path.Combine(project, "fixture.slnx"), "<Solution>\n  <Project Path=\"app/app.csproj\" />\n</Solution>\n");
        var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = project, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in new[] { "restore", "fixture.slnx", "--nologo" }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string log = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"dotnet restore of the fixture solution failed:\n{log}");
    }
}
