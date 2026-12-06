using System.Net;
using System.Text;
using Sbx.Engine;

namespace Sbx.Engine.Tests.Proxy;

public class ProxyParsingTests
{
    [Fact]
    public void SniFromAClientHelloIsTheHostName() =>
        Assert.Equal("api.anthropic.com", TlsClientHello.TryGetSni(ClientHello.Build("api.anthropic.com")));

    [Fact]
    public void SniWithOtherExtensionsBeforeItIsFound() =>
        Assert.Equal("example.org", TlsClientHello.TryGetSni(ClientHello.Build("example.org", extraExtensionFirst: true)));

    [Fact]
    public void NoSniTruncatedOrGarbageGivesNoneWithoutThrowing()
    {
        Assert.Null(TlsClientHello.TryGetSni(ClientHello.Build(null)));
        byte[] full = ClientHello.Build("api.anthropic.com");
        for (int n = 0; n < full.Length; n++)
            Assert.Null(TlsClientHello.TryGetSni(full.AsSpan(0, n)));
        Assert.Null(TlsClientHello.TryGetSni("GET / HTTP/1.1\r\n\r\n"u8));
        var random = new Random(42);
        for (int i = 0; i < 2000; i++)
        {
            byte[] junk = new byte[random.Next(0, 300)];
            random.NextBytes(junk);
            if (junk.Length > 0) junk[0] = 0x16;
            if (junk.Length > 5) junk[5] = 0x01;
            _ = TlsClientHello.TryGetSni(junk);
        }
    }

    [Theory]
    [InlineData("CONNECT api.anthropic.com:443 HTTP/1.1", "api.anthropic.com", 443)]
    [InlineData("CONNECT API.Anthropic.com:8443 HTTP/1.0", "api.anthropic.com", 8443)]
    [InlineData("CONNECT [2001:db8::1]:443 HTTP/1.1", "2001:db8::1", 443)]
    public void ConnectLineIsParsed(string line, string host, int port)
    {
        var r = Assert.IsType<ProxyRequest.Connect>(ProxyRequest.Parse(line));
        Assert.Equal(host, r.Host);
        Assert.Equal(port, r.Port);
    }

    [Theory]
    [InlineData("CONNECT api.anthropic.com HTTP/1.1")]
    [InlineData("CONNECT api.anthropic.com:http HTTP/1.1")]
    [InlineData("CONNECT api.anthropic.com:99999 HTTP/1.1")]
    [InlineData("CONNECT :443 HTTP/1.1")]
    [InlineData("CONNECT api.anthropic.com:443")]
    [InlineData("CONNECT api.anthropic.com:443 SPDY/3")]
    [InlineData("")]
    [InlineData("connect api.anthropic.com:443 HTTP/1.1")]
    public void MalformedConnectGivesNone(string line) => Assert.Null(ProxyRequest.Parse(line));

    [Fact]
    public void AbsoluteFormGetIsParsed()
    {
        var r = Assert.IsType<ProxyRequest.Http>(ProxyRequest.Parse("GET http://c.pki.goog/r/r4.crl?x=1 HTTP/1.1"));
        Assert.Equal("GET", r.Method);
        Assert.Equal("c.pki.goog", r.Host);
        Assert.Equal(80, r.Port);
        Assert.Equal("/r/r4.crl?x=1", r.PathAndQuery);
        Assert.Equal("HTTP/1.1", r.Version);
    }

    [Fact]
    public void OtherMethodsAndPortsParseSoThePolicyCanRefuseThem()
    {
        var r = Assert.IsType<ProxyRequest.Http>(ProxyRequest.Parse("POST http://c.pki.goog:8080/ HTTP/1.1"));
        Assert.Equal("POST", r.Method);
        Assert.Equal(8080, r.Port);
    }

    [Theory]
    [InlineData("GET /path HTTP/1.1")]
    [InlineData("GET https://c.pki.goog/ HTTP/1.1")]
    [InlineData("GET http:///nohost HTTP/1.1")]
    [InlineData("GET http://user@c.pki.goog/ HTTP/1.1")]
    public void OriginFormAndOtherTargetsAreRefused(string line) => Assert.Null(ProxyRequest.Parse(line));

    [Theory]
    [InlineData("api.anthropic.com", true)]
    [InlineData("API.ANTHROPIC.COM", true)]
    [InlineData("eu.sentry.io", true)]
    [InlineData("platform.claude.com", true)]
    [InlineData("claude.com", false)]
    [InlineData("evilanthropic.com", false)]
    [InlineData("api.anthropic.com.evil.com", false)]
    [InlineData("anthropic.com", false)]
    [InlineData("c.pki.goog", false)]
    public void ConnectDomainMatchIsExactOrSubdomain(string host, bool allowed) =>
        Assert.Equal(allowed, ProxyLists.IsConnectHostAllowed(host));

    [Theory]
    [InlineData("c.pki.goog", true)]
    [InlineData("ocsp.digicert.com", true)]
    [InlineData("x1.c.lencr.org", true)]
    [InlineData("api.anthropic.com", false)]
    [InlineData("evilpki.goog", false)]
    public void HttpDomainMatchCoversTheCertificateAuthorities(string host, bool allowed) =>
        Assert.Equal(allowed, ProxyLists.IsHttpHostAllowed(host));

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("127.8.8.8", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("::", false)]
    [InlineData("::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("::ffff:169.254.1.1", false)]
    [InlineData("ff02::1", false)]
    [InlineData("160.79.104.10", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("8.8.8.8", true)]
    [InlineData("2607:6bc0::10", true)]
    [InlineData("::ffff:8.8.8.8", true)]
    public void OnlyPublicAddressesArePublic(string address, bool isPublic) =>
        Assert.Equal(isPublic, AddressPolicy.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("1.2.3.4", true)]
    [InlineData("2001:db8::1", true)]
    [InlineData("api.anthropic.com", false)]
    public void IpLiteralsAreRecognised(string host, bool literal) => Assert.Equal(literal, AddressPolicy.IsIpLiteral(host));

    [Fact]
    public void ClientHelloBuilderProducesAHandshakeRecord() =>
        Assert.Equal(0x16, ClientHello.Build("x")[0]);

    internal static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);
}
