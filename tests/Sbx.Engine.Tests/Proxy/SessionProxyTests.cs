using System.Net;
using System.Net.Sockets;
using System.Text;
using Sbx.Engine;

namespace Sbx.Engine.Tests.Proxy;

public sealed class SessionProxyTests : IAsyncLifetime
{
    readonly FakeUpstream upstream = new();
    readonly ListLogger log = new();
    SessionProxy proxy = null!;

    public async ValueTask InitializeAsync() => proxy = await SessionProxy.StartAsync(upstream, log, CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        await proxy.DisposeAsync();
        upstream.Dispose();
    }

    static CancellationToken Timeout => new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token;

    async Task<NetworkStream> OpenAsync()
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port, Timeout);
        return client.GetStream();
    }

    static Task SendAsync(Stream s, string text) => s.WriteAsync(Encoding.ASCII.GetBytes(text), Timeout).AsTask();

    /// <summary>Reads until the peer closes (or 10 s pass).</summary>
    static async Task<string> ReadToEndAsync(Stream s)
    {
        var ms = new MemoryStream();
        try { await s.CopyToAsync(ms, Timeout); }
        catch (Exception e) when (e is IOException or OperationCanceledException) { }
        return Encoding.ASCII.GetString(ms.ToArray());
    }

    static async Task<string> ReadHeadAsync(Stream s)
    {
        var sb = new StringBuilder();
        byte[] one = new byte[1];
        while (!sb.ToString().EndsWith("\r\n\r\n") && await s.ReadAsync(one, Timeout) == 1) sb.Append((char)one[0]);
        return sb.ToString();
    }

    static async Task<byte[]> ReadExactlyAsync(Stream s, int n)
    {
        byte[] buf = new byte[n];
        await s.ReadExactlyAsync(buf, Timeout);
        return buf;
    }

    async Task<string> ConnectAsync(Stream s, string target) { await SendAsync(s, $"CONNECT {target} HTTP/1.1\r\nHost: {target}\r\n\r\n"); return await ReadHeadAsync(s); }

    [Theory]
    [InlineData("api.anthropic.com", "160.79.104.10")]
    [InlineData("platform.claude.com", "104.18.1.1")]
    public async Task ConnectToAnAllowedDomainIsTunnelledToItsResolvedAddress(string host, string address)
    {
        await using var s = await OpenAsync();
        Assert.StartsWith("HTTP/1.1 200", await ConnectAsync(s, $"{host}:443"));

        byte[] hello = ClientHello.Build(host);
        await s.WriteAsync(hello, Timeout);
        await SendAsync(s, "more");
        byte[] echoed = await ReadExactlyAsync(s, hello.Length + 4);
        Assert.Equal([.. hello, .. Encoding.ASCII.GetBytes("more")], echoed);
        Assert.Equal([new IPEndPoint(IPAddress.Parse(address), 443)], upstream.Connected);
    }

    [Theory]
    [InlineData("example.com:443")]
    [InlineData("c.pki.goog:443")]
    public async Task ConnectElsewhereOrToACertificateAuthorityIsForbidden(string target)
    {
        await using var s = await OpenAsync();
        Assert.StartsWith("HTTP/1.1 403", await ConnectAsync(s, target));
        Assert.Empty(upstream.Connected);
    }

    [Fact]
    public async Task PlainGetToACertificateAuthorityIsForwardedAndTheResponseRelayed()
    {
        upstream.Behaviour = async st =>
        {
            byte[] buf = new byte[4096];
            var got = new StringBuilder();
            while (!got.ToString().Contains("\r\n\r\n")) got.Append(Encoding.ASCII.GetString(buf, 0, await st.ReadAsync(buf)));
            await st.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 3\r\n\r\ncrl"u8.ToArray());
        };
        await using var s = await OpenAsync();
        await SendAsync(s, "GET http://c.pki.goog/r/r4.crl HTTP/1.1\r\nHost: c.pki.goog\r\nProxy-Connection: keep-alive\r\nUser-Agent: t\r\n\r\n");

        Assert.Equal("HTTP/1.1 200 OK\r\nContent-Length: 3\r\n\r\ncrl", await ReadToEndAsync(s));
        await WaitAsync(() => !upstream.Received.IsEmpty);
        string sent = Encoding.ASCII.GetString(upstream.Received.Single());
        Assert.StartsWith("GET /r/r4.crl HTTP/1.1\r\n", sent);
        Assert.Contains("Host: c.pki.goog\r\n", sent);
        Assert.Contains("User-Agent: t\r\n", sent);
        Assert.Contains("Connection: close\r\n", sent);
        Assert.DoesNotContain("Proxy-Connection", sent);
        Assert.Equal([new IPEndPoint(IPAddress.Parse("142.250.1.1"), 80)], upstream.Connected);
        Assert.Equal(["c.pki.goog"], upstream.Resolved);
    }

    [Fact]
    public async Task PlainGetElsewhereIsForbidden()
    {
        await using var s = await OpenAsync();
        await SendAsync(s, "GET http://example.com/ HTTP/1.1\r\nHost: example.com\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 403", await ReadToEndAsync(s));
        Assert.Empty(upstream.Connected);
    }

    [Theory]
    [InlineData("HELLO\r\n\r\n")]
    [InlineData("GET /index.html HTTP/1.1\r\nHost: c.pki.goog\r\n\r\n")]
    [InlineData("CONNECT api.anthropic.com:443 HTTP/1.1\r\nX: \u0001\r\n\r\n")]
    public async Task MalformedRequestGets400AndTheProxyKeepsServing(string request)
    {
        await using (var s = await OpenAsync())
        {
            await SendAsync(s, request);
            Assert.StartsWith("HTTP/1.1 400", await ReadToEndAsync(s));
        }
        await using var next = await OpenAsync();
        Assert.StartsWith("HTTP/1.1 403", await ConnectAsync(next, "example.com:443"));
    }

    [Fact]
    public async Task OversizedRequestLineGets400AndClosesTheConnection()
    {
        await using var s = await OpenAsync();
        await SendAsync(s, "GET http://c.pki.goog/" + new string('a', ProxyConnection.MaxHeaderBytes + 100));
        Assert.StartsWith("HTTP/1.1 400", await ReadToEndAsync(s));
    }

    [Fact]
    public async Task EachDecisionIsLoggedWithHostAndVerdict()
    {
        await using (var s = await OpenAsync())
            await ConnectAsync(s, "example.com:443");
        await using (var s = await OpenAsync())
        {
            await ConnectAsync(s, "api.anthropic.com:443");
            await s.WriteAsync(ClientHello.Build("api.anthropic.com"), Timeout);
            await ReadExactlyAsync(s, 5);
        }

        await WaitAsync(() => log.All.Contains("allow CONNECT api.anthropic.com:443"));
        Assert.Contains("deny CONNECT example.com:443", log.All);
    }

    [Fact]
    public async Task AllowedConnectWithAnotherSniIsRefusedWithoutConnectingUpstream()
    {
        await using var s = await OpenAsync();
        Assert.StartsWith("HTTP/1.1 200", await ConnectAsync(s, "api.anthropic.com:443"));
        await s.WriteAsync(ClientHello.Build("example.com"), Timeout);

        Assert.Equal("", await ReadToEndAsync(s));
        Assert.Empty(upstream.Connected);
        Assert.Contains("SNI example.com differs", log.All);
    }

    [Fact]
    public async Task DisallowedConnectWithAllowedSniIsForbiddenBeforeTheTunnelOpens()
    {
        await using var s = await OpenAsync();
        await SendAsync(s, "CONNECT example.com:443 HTTP/1.1\r\n\r\n");
        await s.WriteAsync(ClientHello.Build("api.anthropic.com"), Timeout);
        string reply = await ReadToEndAsync(s);
        Assert.StartsWith("HTTP/1.1 403", reply);
        Assert.DoesNotContain("200", reply);
        Assert.Empty(upstream.Connected);
    }

    [Fact]
    public async Task PlainBytesInsteadOfAClientHelloAreRefusedWithoutConnectingUpstream()
    {
        await using var s = await OpenAsync();
        await ConnectAsync(s, "api.anthropic.com:443");
        await SendAsync(s, "GET / HTTP/1.1\r\nHost: api.anthropic.com\r\n\r\n");
        Assert.Equal("", await ReadToEndAsync(s));
        Assert.Empty(upstream.Connected);
    }

    [Fact]
    public async Task ClientHelloWithoutSniIsRefusedWithoutConnectingUpstream()
    {
        await using var s = await OpenAsync();
        await ConnectAsync(s, "api.anthropic.com:443");
        await s.WriteAsync(ClientHello.Build(null), Timeout);
        Assert.Equal("", await ReadToEndAsync(s));
        Assert.Empty(upstream.Connected);
    }

    [Theory]
    [InlineData("api.anthropic.com:8443")]
    [InlineData("api.anthropic.com:80")]
    [InlineData("160.79.104.10:443")]
    [InlineData("[2607:6bc0::10]:443")]
    public async Task ConnectToAnotherPortOrAnIpLiteralIsForbidden(string target)
    {
        await using var s = await OpenAsync();
        Assert.StartsWith("HTTP/1.1 403", await ConnectAsync(s, target));
        Assert.Empty(upstream.Resolved);
    }

    [Theory]
    [InlineData("POST http://c.pki.goog/ HTTP/1.1\r\nHost: c.pki.goog\r\nContent-Length: 0\r\n\r\n")]
    [InlineData("HEAD http://c.pki.goog/ HTTP/1.1\r\nHost: c.pki.goog\r\n\r\n")]
    [InlineData("GET http://c.pki.goog:8080/ HTTP/1.1\r\nHost: c.pki.goog:8080\r\n\r\n")]
    [InlineData("GET http://c.pki.goog/ HTTP/1.1\r\nHost: example.com\r\n\r\n")]
    [InlineData("GET http://c.pki.goog/ HTTP/1.1\r\nHost: c.pki.goog\r\nHost: example.com\r\n\r\n")]
    [InlineData("GET http://142.250.1.1/ HTTP/1.1\r\n\r\n")]
    public async Task PlainHttpOtherThanGetToPort80OfTheNamedHostIsForbidden(string request)
    {
        await using var s = await OpenAsync();
        await SendAsync(s, request);
        Assert.StartsWith("HTTP/1.1 403", await ReadToEndAsync(s));
        Assert.Empty(upstream.Connected);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.5")]
    [InlineData("192.168.0.2")]
    [InlineData("169.254.169.254")]
    [InlineData("0.0.0.0")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:10.0.0.1")]
    public async Task AllowedNameResolvingToANonPublicAddressIsRefused(string address)
    {
        upstream.Dns["api.anthropic.com"] = [IPAddress.Parse(address)];
        upstream.Dns["c.pki.goog"] = [IPAddress.Parse(address)];

        await using (var s = await OpenAsync())
            Assert.StartsWith("HTTP/1.1 403", await ConnectAsync(s, "api.anthropic.com:443"));
        await using (var s = await OpenAsync())
        {
            await SendAsync(s, "GET http://c.pki.goog/ HTTP/1.1\r\nHost: c.pki.goog\r\n\r\n");
            Assert.StartsWith("HTTP/1.1 403", await ReadToEndAsync(s));
        }
        Assert.Empty(upstream.Connected);
    }

    [Fact]
    public async Task MixedAnswersConnectOnlyToThePublicAddress()
    {
        upstream.Dns["api.anthropic.com"] = [IPAddress.Loopback, IPAddress.Parse("160.79.104.10")];
        await using var s = await OpenAsync();
        await ConnectAsync(s, "api.anthropic.com:443");
        await s.WriteAsync(ClientHello.Build("api.anthropic.com"), Timeout);
        await ReadExactlyAsync(s, 5);
        Assert.Equal([new IPEndPoint(IPAddress.Parse("160.79.104.10"), 443)], upstream.Connected);
    }

    [Fact]
    public async Task TunnelGoesToTheConnectHostNeverToAHostNamedLaterInTheStream()
    {
        await using var s = await OpenAsync();
        await ConnectAsync(s, "api.anthropic.com:443");
        await s.WriteAsync(ClientHello.Build("api.anthropic.com"), Timeout);
        await SendAsync(s, "GET / HTTP/1.1\r\nHost: example.com\r\n\r\nCONNECT example.com:443 HTTP/1.1\r\n\r\n");
        await ReadExactlyAsync(s, 10);

        Assert.Equal(["api.anthropic.com"], upstream.Resolved);
        Assert.Equal([new IPEndPoint(IPAddress.Parse("160.79.104.10"), 443)], upstream.Connected);
    }

    [Fact]
    [Trait("Category", "integration")]
    public async Task ListensOnLoopbackOnlyAndDisposeClosesListenerAndOpenTunnels()
    {
        Assert.NotEqual(0, proxy.Port);
        var s = await OpenAsync();
        await ConnectAsync(s, "api.anthropic.com:443");
        byte[] hello = ClientHello.Build("api.anthropic.com");
        await s.WriteAsync(hello, Timeout);
        await ReadExactlyAsync(s, hello.Length);

        var lan = Dns.GetHostAddresses(Dns.GetHostName()).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
        if (lan is not null)
            await Assert.ThrowsAnyAsync<SocketException>(async () => { using var c = new TcpClient(); await c.ConnectAsync(lan, proxy.Port, Timeout); });

        await proxy.DisposeAsync();

        Assert.Equal("", await ReadToEndAsync(s));
        await Assert.ThrowsAnyAsync<SocketException>(async () => { using var c = new TcpClient(); await c.ConnectAsync(IPAddress.Loopback, proxy.Port, Timeout); });
    }

    [Fact]
    public async Task OnlyTheProxiedPresetGetsAProxy()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => SessionProxy.StartAsync(NetworkPreset.None, log, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => SessionProxy.StartAsync(NetworkPreset.All, log, CancellationToken.None));
    }

    static async Task WaitAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < until) await Task.Delay(20);
        Assert.True(condition());
    }
}
