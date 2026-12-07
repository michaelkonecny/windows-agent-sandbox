using System.Text.Json.Nodes;

namespace Sbx.SystemTests;

/// <summary>S16–S19: what <c>sbx start</c> refuses or warns about before the session.</summary>
public sealed class StartCheckTests(SystemSuite suite) : SystemTest(suite)
{
    [Fact]
    public void S16_MissingMountSourceRefusesTheStart()
    {
        Suite.Require();
        string project = NewProject();
        string missing = Path.Combine(Suite.Fixtures, "gone-" + Guid.NewGuid().ToString("N")[..6]);
        SystemSuite.Configure(project, "cmd", moreMounts: new JsonArray(new JsonObject { ["source"] = missing }));
        var r = Sbx.Session(new Shell("cmd"), project, [new Shell("cmd").Ready()]);
        r.ExpectError(Path.GetFileName(missing));
        Assert.Empty(r.Probes);
    }

    [Fact]
    public void S17_InvalidJsonRefusesTheStart()
    {
        Suite.Require();
        string project = NewProject();
        string path = SystemSuite.Configure(project, "cmd");
        File.WriteAllText(path, "{ \"shell\": \"cmd\", ");
        Sbx.Session(new Shell("cmd"), project, []).ExpectError("config.json");
    }

    public static TheoryData<string> MissingSources => new("file-missing", "env-unset", "file-empty");

    [Theory, MemberData(nameof(MissingSources))]
    public void S18_MissingEnvironmentSourceRefusesTheStart(string kind)
    {
        Suite.Require();
        string project = NewProject();
        string missing = Path.Combine(Suite.Fixtures, $"nofile-{Guid.NewGuid():N}.txt"[..20]);
        string empty = Path.Combine(Suite.Fixtures, $"empty-{Guid.NewGuid():N}.txt"[..19]);
        File.WriteAllText(empty, "  \r\n");
        const string unset = "SBXSYS_UNSET_VAR";
        JsonNode source = kind switch
        {
            "file-missing" => new JsonObject { ["file"] = missing },
            "env-unset" => new JsonObject { ["env"] = unset },
            _ => new JsonObject { ["file"] = empty },
        };
        SystemSuite.Configure(project, "cmd", environment: new JsonObject { ["SBXSYS_TOKEN"] = source });
        string named = kind switch { "file-missing" => missing, "env-unset" => unset, _ => empty };

        var r = Sbx.Session(new Shell("cmd"), project, [], env: new Dictionary<string, string?> { [unset] = null });

        r.ExpectError("SBXSYS_TOKEN", named);
    }

    [Fact]
    public void S19_TargetOutsideTheProfileWarnsAndMountsAtTheRealPath()
    {
        Suite.Require();
        var shell = new Shell("cmd");
        string project = NewProject();
        SystemSuite.Configure(project, "cmd", moreMounts: new JsonArray(
            new JsonObject { ["source"] = Suite.Sibling, ["target"] = @"C:\elsewhere", ["mode"] = "ro" }));

        var r = Sbx.Session(shell, project, [shell.Read("real", Path.Combine(Suite.Sibling, "sibling.txt"), "sibling")]);

        r.ExpectCode(0).Expect(("real", "OK"));
        var warnings = r.Stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => l.StartsWith("warning: ")).ToList();
        Assert.Contains(@"C:\elsewhere", Assert.Single(warnings));
    }
}
