using System.Net;

namespace Sbx.SystemTests;

/// <summary>S38–S49, per shell: what each network preset lets a session reach.</summary>
public sealed class NetworkTests(SystemSuite suite) : SystemTest(suite)
{
    const string Api = "api.anthropic.com";

    public static TheoryData<string> Shells => Shell.Names;

    static readonly Shell Cmd = new("cmd");

    RunningSbx Held(string project) => Hold(project, Cmd);

    static SbxResult Finish(RunningSbx s, params string[] lines) => Finish(s, Cmd, lines);

    string Project(string shell, string network, string stem = "net")
    {
        string project = NewProject(stem);
        SystemSuite.Configure(project, shell, network);
        return project;
    }

    [Theory, MemberData(nameof(Shells))]
    public void S38_NoneHasNoProxyAndNoDirectRoute(string name)
    {
        var shell = Suite.RequireShell(name);
        Sbx.Session(shell, Project(name, "none"), [
            shell.EnvSet("proxy", "HTTPS_PROXY"),
            shell.Direct("direct", "https://example.com/"),
        ]).ExpectCode(0).Expect(("proxy", "DENIED"), ("direct", "DENIED"));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S39_ClaudeApiOnlyReachesTheApiThroughTheProxy(string name)
    {
        var shell = Suite.RequireShell(name);
        Sbx.Session(shell, Project(name, "claude-api-only"), [
            shell.Http("api", Api),
            shell.Http("platform", "platform.claude.com"),
            shell.Http("example", "example.com"),
        ]).ExpectCode(0).Expect(("api", "OK"), ("platform", "OK"), ("example", "DENIED"));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S40_ClaudeApiOnlyHasNoDirectRoute(string name)
    {
        var shell = Suite.RequireShell(name);
        Sbx.Session(shell, Project(name, "claude-api-only"), [shell.Direct("direct", $"https://{Api}/")])
            .ExpectCode(0).Expect(("direct", "DENIED"));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S41_OnlyTheSessionsOwnLoopbackPortIsReachable(string name)
    {
        var shell = Suite.RequireShell(name);
        using var listener = new HostListener(IPAddress.Loopback);
        Sbx.Session(shell, Project(name, "claude-api-only"), [
            shell.Direct("other", $"http://127.0.0.1:{listener.Port}/"),
            shell.Direct("own", shell.Ref("HTTPS_PROXY") + "/"),
        ]).ExpectCode(0).Expect(("other", "DENIED"), ("own", "OK"));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S42_AllReachesAnything(string name)
    {
        var shell = Suite.RequireShell(name);
        Sbx.Session(shell, Project(name, "all"), [shell.Direct("example", "https://example.com/")])
            .ExpectCode(0).Expect(("example", "OK"));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S43_PresetsOfConcurrentSandboxesStaySeparate(string name)
    {
        var shell = Suite.RequireShell(name);
        using var b = Held(Project("cmd", "claude-api-only", "b"));

        Sbx.Session(shell, Project(name, "none", "a"), [shell.Http("api", Api), shell.Direct("direct", $"https://{Api}/")])
            .ExpectCode(0).Expect(("api", "DENIED"), ("direct", "DENIED"));
        Finish(b, Cmd.Http("api", Api)).ExpectCode(0).Expect(("api", "OK"));
    }

    [Fact]
    public void S44_EachSessionHasItsOwnProxyPort()
    {
        Suite.Require();
        string project = Project("cmd", "claude-api-only");
        using var one = Held(project);
        using var two = Held(project);

        var ports = Sessions(project).Select(s => s.Port).ToList();
        Assert.Equal(2, ports.Count);
        Assert.All(ports, p => Assert.NotNull(p));
        Assert.NotEqual(ports[0], ports[1]);
        Finish(one, Cmd.Http("api", Api)).ExpectCode(0).Expect(("api", "OK"));
        Finish(two, Cmd.Http("api", Api)).ExpectCode(0).Expect(("api", "OK"));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S45_AnotherSessionsProxyIsUnreachable(string name)
    {
        var shell = Suite.RequireShell(name);
        string b = Project("cmd", "claude-api-only", "b");
        using var held = Held(b);
        int port = Assert.Single(Sessions(b)).Port ?? throw new Xunit.Sdk.XunitException("B has no proxy port");

        Sbx.Session(shell, Project(name, "claude-api-only", "a"), [
            shell.Http("cross", Api, via: $"http://127.0.0.1:{port}"),
            shell.Http("own", Api),
        ]).ExpectCode(0).Expect(("cross", "DENIED"), ("own", "OK"));
        Finish(held).ExpectCode(0);
    }

    [Fact]
    public async Task S46_TheHostKeepsItsNetworkWhileSandboxesRun()
    {
        Suite.Require();
        using var held = Held(Project("cmd", "claude-api-only"));
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var response = await http.GetAsync("https://example.com/", TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"host got {(int)response.StatusCode}");
        Finish(held).ExpectCode(0);
    }

    [Theory, MemberData(nameof(Shells))]
    public void S47_NativeCurlWithStrictRevocationUsesTheProxy(string name)
    {
        var shell = Suite.RequireShell(name);
        Sbx.Session(shell, Project(name, "claude-api-only"), [
            shell.Plain("api", $"https://{Api}/", "--max-time 30"),
            shell.Plain("example", "https://example.com/"),
        ]).ExpectCode(0).Expect(("api", "OK"), ("example", "DENIED"));
    }

    static string WebRequest(string id, string url, string extra = "") =>
        $"try {{ $null = Invoke-WebRequest -UseBasicParsing -TimeoutSec 20 {extra} -Uri '{url}'; 'PROBE {id} OK' }} " +
        $"catch {{ if ($_.Exception.Response) {{ 'PROBE {id} OK' }} else {{ 'PROBE {id} DENIED' }} }}";

    [Fact]
    public void S48_PwshInvokeWebRequestUsesTheProxyWithoutBeingTold()
    {
        var shell = Suite.RequireShell("pwsh");
        Sbx.Session(shell, Project("pwsh", "claude-api-only"), [
            WebRequest("api", $"https://{Api}/"),
            WebRequest("example", "https://example.com/"),
        ]).ExpectCode(0).Expect(("api", "OK"), ("example", "DENIED"));
        Sbx.Session(shell, Project("pwsh", "none"), [WebRequest("api", $"https://{Api}/")])
            .ExpectCode(0).Expect(("api", "DENIED"));
    }

    [Fact]
    public void S48_WindowsPowerShellNeedsTheProxyNamed()
    {
        var shell = Suite.RequireShell("powershell");
        Sbx.Session(shell, Project("powershell", "claude-api-only"), [
            WebRequest("bare", $"https://{Api}/"),
            WebRequest("named", $"https://{Api}/", "-Proxy $env:HTTPS_PROXY"),
        ]).ExpectCode(0).Expect(("bare", "DENIED"), ("named", "OK"));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S49_GitWithSchannelUnderAll(string name)
    {
        var shell = Suite.RequireShell(name);
        string git = Path.Combine(Suite.Install, "git", "cmd", "git.exe");
        const string args = "-c http.sslBackend=schannel ls-remote https://github.com/git/git HEAD";
        string probe = name switch
        {
            "cmd" => $"\"{git}\" {args} 2>nul | findstr /c:\"HEAD\" >nul && echo PROBE git OK || echo PROBE git DENIED",
            "git-bash" => $"'{git.Replace('\\', '/')}' {args} 2>/dev/null | grep -q HEAD && echo \"PROBE git OK\" || echo \"PROBE git DENIED\"",
            _ => $"if ((& '{git}' {args} 2>$null) -match 'HEAD') {{ 'PROBE git OK' }} else {{ 'PROBE git DENIED' }}",
        };
        Sbx.Session(shell, Project(name, "all"), [probe]).ExpectCode(0).Expect(("git", "OK"));
    }
}
