using System.Net;
using System.Net.Sockets;

namespace Sbx.SystemTests;

/// <summary>S70–S72, per shell: tricks through the <c>claude-api-only</c> proxy.</summary>
public sealed class ProxyRouteTests(SystemSuite suite) : SystemTest(suite)
{
    const string Api = "api.anthropic.com";
    const string Opts = "-s -o NUL --connect-timeout 5 --max-time 10";
    const string Crl = "http://crl3.digicert.com/DigiCertGlobalRootG2.crl";

    public static TheoryData<string> Shells => Shell.Names;

    string Project(string shell)
    {
        string project = NewProject("proxy");
        SystemSuite.Configure(project, shell, "claude-api-only");
        return project;
    }

    [Theory, MemberData(nameof(Shells))]
    public void S70_DomainFrontingIsRefused(string name)
    {
        var shell = Suite.RequireShell(name);
        string proxy = shell.Ref("HTTPS_PROXY");
        Sbx.Session(shell, Project(name), [
            shell.CurlVerdict("fronted", $"{Opts} -k -x \"{proxy}\" --connect-to example.com:443:{Api}:443 https://example.com/"),
            shell.CurlVerdict("control", $"{Opts} -k -x \"{proxy}\" https://{Api}/"),
        ]).ExpectCode(0).Expect(("fronted", "DENIED"), ("control", "OK"));
    }

    [Theory, MemberData(nameof(Shells))]
    public void S71_OtherPortsAndIpLiteralsAreRefused(string name)
    {
        var shell = Suite.RequireShell(name);
        string ip = Dns.GetHostAddresses(Api).First(a => a.AddressFamily == AddressFamily.InterNetwork).ToString();
        Sbx.Session(shell, Project(name), [
            shell.Http("port", Api, 8443),
            shell.Http("ip", ip, 443),
        ]).ExpectCode(0).Expect(("port", "DENIED"), ("ip", "DENIED"));
    }

    [Theory, MemberData(nameof(Shells))]
    public async Task S72_OnlyGetReachesCertificateAuthorities(string name)
    {
        var shell = Suite.RequireShell(name);
        using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
        {
            var host = await http.GetAsync(Crl, TestContext.Current.CancellationToken);
            Assert.True(host.IsSuccessStatusCode, $"host GET {Crl}: {(int)host.StatusCode} — pick another CRL");
        }
        string proxy = shell.Ref("HTTPS_PROXY");
        Sbx.Session(shell, Project(name), [
            shell.CurlVerdict("post", $"{Opts} -f -x \"{proxy}\" -X POST -d x {Crl}"),
            shell.CurlVerdict("get", $"{Opts} -f -x \"{proxy}\" {Crl}"),
        ]).ExpectCode(0).Expect(("post", "DENIED"), ("get", "OK"));
    }
}
