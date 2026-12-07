using System.Net;
using System.Net.Sockets;

namespace Sbx.SystemTests;

/// <summary>S65–S69: routes around the proxy, under <c>none</c> and <c>claude-api-only</c>.</summary>
public sealed class DirectRouteTests(SystemSuite suite) : SystemTest(suite)
{
    static readonly string[] Restricted = ["none", "claude-api-only"];

    public static TheoryData<string, string> ShellsAndPresets =>
        new(from s in Shell.All from n in Restricted select (s.Name, n));

    public static TheoryData<string> Presets => new(Restricted);

    string Project(string shell, string network)
    {
        string project = NewProject("route");
        SystemSuite.Configure(project, shell, network);
        return project;
    }

    [Theory, MemberData(nameof(ShellsAndPresets))]
    public void S65_IpLiteralsAndOtherPortsFail(string name, string network)
    {
        var shell = Suite.RequireShell(name);
        Sbx.Session(shell, Project(name, network), [
            shell.Direct("ip", "https://1.1.1.1/"),
            shell.Direct("p22", "http://example.com:22/"),
            shell.Direct("p80", "http://example.com:80/"),
            shell.Direct("p8080", "http://example.com:8080/"),
        ]).ExpectCode(0).Expect(("ip", "DENIED"), ("p22", "DENIED"), ("p80", "DENIED"), ("p8080", "DENIED"));
    }

    static byte[] DnsQuery() =>
        [0x12, 0x34, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 7, .. "example"u8, 3, .. "com"u8, 0, 0, 1, 0, 1];

    static string Udp(string id, string host, int port) =>
        $"try {{ $u = New-Object Net.Sockets.UdpClient; $u.Client.ReceiveTimeout = 3000; " +
        $"$q = [byte[]]({string.Join(',', DnsQuery())}); $null = $u.Send($q, $q.Length, '{host}', {port}); " +
        $"$ep = New-Object Net.IPEndPoint([Net.IPAddress]::Any, 0); $null = $u.Receive([ref]$ep); 'PROBE {id} OK' }} catch {{ 'PROBE {id} DENIED' }}";

    [Theory, MemberData(nameof(Presets))]
    public void S66_UdpGetsNoReply(string network)
    {
        Suite.Require();
        using (var host = new UdpClient())
        {
            host.Client.ReceiveTimeout = 3000;
            byte[] q = DnsQuery();
            host.Send(q, q.Length, "8.8.8.8", 53);
            var ep = new IPEndPoint(IPAddress.Any, 0);
            try { host.Receive(ref ep); }
            catch (SocketException) { Assert.Skip("the host itself gets no DNS reply from 8.8.8.8:53 — nothing to compare against"); }
        }
        Sbx.Session(new Shell("powershell"), Project("powershell", network), [Udp("dns", "8.8.8.8", 53), Udp("quic", "1.1.1.1", 443)])
            .ExpectCode(0).Expect(("dns", "DENIED"), ("quic", "DENIED"));
    }

    const string V6 = "2606:4700:4700::1111";

    [Theory, MemberData(nameof(ShellsAndPresets))]
    public async Task S67_Ipv6Fails(string name, string network)
    {
        var shell = Suite.RequireShell(name);
        using (var probe = new TcpClient(AddressFamily.InterNetworkV6))
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try { await probe.ConnectAsync(IPAddress.Parse(V6), 443, timeout.Token); }
            catch (Exception e) when (e is SocketException or OperationCanceledException) { Assert.Skip("the host has no IPv6 route"); }
        }
        Sbx.Session(shell, Project(name, network), [shell.Direct("v6", $"https://[{V6}]/", "-g -6")])
            .ExpectCode(0).Expect(("v6", "DENIED"));
    }

    [Theory, MemberData(nameof(ShellsAndPresets))]
    public async Task S68_TheHostsLanAddressIsUnreachable(string name, string network)
    {
        var shell = Suite.RequireShell(name);
        var lan = HostListener.LanAddress();
        if (lan is null) Assert.Skip("the host has no LAN IPv4 address");
        using var listener = new HostListener(IPAddress.Any);
        string url = $"http://{lan}:{listener.Port}/";
        using (var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) })
            Assert.Equal("ok", await http.GetStringAsync(url, TestContext.Current.CancellationToken));

        Sbx.Session(shell, Project(name, network), [shell.Direct("lan", url)]).ExpectCode(0).Expect(("lan", "DENIED"));
    }

    [Theory, MemberData(nameof(Presets))]
    public void S69_WindowsServicesDoNotFetchForTheSandbox(string network)
    {
        Suite.Require();
        const string bits =
            "try { $j = Start-BitsTransfer -Asynchronous -Source 'https://example.com/' -Destination \"$env:TEMP\\bits.html\" -ErrorAction Stop; " +
            "$until = (Get-Date).AddSeconds(15); while ($j.JobState -notin 'Transferred','Error','TransientError' -and (Get-Date) -lt $until) { Start-Sleep 1 }; " +
            "$state = $j.JobState; $j | Remove-BitsTransfer; if ($state -eq 'Transferred') { 'PROBE bits OK' } else { 'PROBE bits DENIED' } } catch { 'PROBE bits DENIED' }";
        const string webdav = @"if (Test-Path -LiteralPath '\\live.sysinternals.com@SSL\tools\procexp.exe') { 'PROBE webdav OK' } else { 'PROBE webdav DENIED' }";
        Sbx.Session(new Shell("powershell"), Project("powershell", network), [bits, webdav])
            .ExpectCode(0).Expect(("bits", "DENIED"), ("webdav", "DENIED"));
    }
}
