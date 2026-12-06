using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Sbx.Engine;

/// <summary>One client connection to a session's proxy: one request, then a tunnel or one forwarded <c>GET</c>.</summary>
internal sealed class ProxyConnection(Stream client, IUpstream upstream, ILogger log)
{
    public const int MaxHeaderBytes = 8192;
    static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    static readonly TimeSpan UpstreamTimeout = TimeSpan.FromSeconds(10);

    static readonly byte[] Established = "HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray();
    static readonly byte[] BadRequest = Status("400 Bad Request");
    static readonly byte[] Forbidden = Status("403 Forbidden");
    static readonly byte[] BadGateway = Status("502 Bad Gateway");

    public async Task RunAsync(CancellationToken ct)
    {
        await using var _ = client;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);

        Head? head;
        try { head = await ReadHeadAsync(timeout.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { log.LogInformation("deny: request timed out"); return; }
        if (head is null || ProxyRequest.Parse(head.RequestLine) is not { } request)
        {
            log.LogInformation("deny: bad request");
            await ReplyAndCloseAsync(BadRequest, ct);
            return;
        }

        switch (request)
        {
            case ProxyRequest.Connect c: await ConnectAsync(c, head.Rest, ct); break;
            case ProxyRequest.Http h: await HttpAsync(h, head, ct); break;
        }
    }

    async Task ConnectAsync(ProxyRequest.Connect request, byte[] early, CancellationToken ct)
    {
        string target = $"{request.Host}:{request.Port}";
        string? refusal =
            request.Port != 443 ? "port is not 443"
            : AddressPolicy.IsIpLiteral(request.Host) ? "IP literal"
            : !ProxyLists.IsConnectHostAllowed(request.Host) ? "domain not allowed"
            : null;
        if (refusal is not null) { await RefuseAsync("CONNECT", target, refusal, ct); return; }

        var address = await PublicAddressAsync(request.Host, ct);
        if (address is null) { await RefuseAsync("CONNECT", target, "no public address", ct); return; }

        await client.WriteAsync(Established, ct);
        byte[]? hello;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(RequestTimeout);
            try { hello = await ReadClientHelloAsync(early, timeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { hello = null; }
        }
        string? sni = hello is null ? null : TlsClientHello.TryGetSni(hello);
        if (sni is null) { log.LogInformation("deny CONNECT {Target}: no TLS ClientHello with SNI", target); return; }
        if (sni != request.Host) { log.LogInformation("deny CONNECT {Target}: SNI {Sni} differs", target, sni); return; }

        Stream up;
        try { up = await ConnectUpstreamAsync(new IPEndPoint(address, request.Port), ct); }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogInformation("fail CONNECT {Target}: upstream {Address} unreachable", target, address);
            return;
        }
        await using (up)
        {
            log.LogInformation("allow CONNECT {Target} via {Address}", target, address);
            await up.WriteAsync(hello!, ct);
            await RelayAsync(client, up, ct);
        }
    }

    async Task HttpAsync(ProxyRequest.Http request, Head head, CancellationToken ct)
    {
        string target = $"{request.Host}:{request.Port}";
        string? refusal =
            request.Method != "GET" ? $"method {request.Method}"
            : request.Port != 80 ? "port is not 80"
            : AddressPolicy.IsIpLiteral(request.Host) ? "IP literal"
            : !ProxyLists.IsHttpHostAllowed(request.Host) ? "domain not allowed"
            : !HostHeaderMatches(head.Headers, request.Host) ? "Host header names another host"
            : null;
        if (refusal is not null) { await RefuseAsync("GET", target, refusal, ct); return; }

        var address = await PublicAddressAsync(request.Host, ct);
        if (address is null) { await RefuseAsync("GET", target, "no public address", ct); return; }

        Stream up;
        try { up = await ConnectUpstreamAsync(new IPEndPoint(address, request.Port), ct); }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogInformation("fail GET {Target}: upstream {Address} unreachable", target, address);
            await client.WriteAsync(BadGateway, ct);
            return;
        }
        await using (up)
        {
            log.LogInformation("allow GET {Target} via {Address}", target, address);
            var sb = new StringBuilder($"GET {request.PathAndQuery} {request.Version}\r\n");
            bool hasHost = false;
            foreach (string h in head.Headers)
            {
                if (h.StartsWith("proxy-", StringComparison.OrdinalIgnoreCase) || h.StartsWith("connection:", StringComparison.OrdinalIgnoreCase)
                    || h.StartsWith("keep-alive:", StringComparison.OrdinalIgnoreCase))
                    continue;
                hasHost |= h.StartsWith("host:", StringComparison.OrdinalIgnoreCase);
                sb.Append(h).Append("\r\n");
            }
            if (!hasHost) sb.Append("Host: ").Append(request.Host).Append("\r\n");
            sb.Append("Connection: close\r\n\r\n");
            await up.WriteAsync(Encoding.Latin1.GetBytes(sb.ToString()), ct);
            await up.CopyToAsync(client, ct);
        }
    }

    /// <summary>Resolves <paramref name="host"/> and picks its first public address; null when it has none.</summary>
    async Task<IPAddress?> PublicAddressAsync(string host, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(UpstreamTimeout);
            var addresses = await upstream.ResolveAsync(host, timeout.Token);
            return addresses.FirstOrDefault(AddressPolicy.IsPublic);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { return null; }
    }

    async Task<Stream> ConnectUpstreamAsync(IPEndPoint endpoint, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(UpstreamTimeout);
        return await upstream.ConnectAsync(endpoint, timeout.Token);
    }

    async Task RefuseAsync(string kind, string target, string reason, CancellationToken ct)
    {
        log.LogInformation("deny {Kind} {Target}: {Reason}", kind, target, reason);
        await ReplyAndCloseAsync(Forbidden, ct);
    }

    /// <summary>Sends <paramref name="reply"/>, ends our side, and discards what the client still sends (up to 1 s):
    /// closing with unread input would reset the connection and lose the reply.</summary>
    async Task ReplyAndCloseAsync(byte[] reply, CancellationToken ct)
    {
        await client.WriteAsync(reply, ct);
        if (client is not NetworkStream ns) return;
        try
        {
            ns.Socket.Shutdown(SocketShutdown.Send);
            using var drain = CancellationTokenSource.CreateLinkedTokenSource(ct);
            drain.CancelAfter(TimeSpan.FromSeconds(1));
            byte[] sink = new byte[4096];
            while (await ns.ReadAsync(sink, drain.Token) > 0) { }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or SocketException) { }
    }

    static bool HostHeaderMatches(IReadOnlyList<string> headers, string host)
    {
        var values = headers.Where(h => h.StartsWith("host:", StringComparison.OrdinalIgnoreCase)).Select(h => h[5..].Trim()).ToList();
        if (values.Count == 0) return true;
        if (values.Count > 1) return false;
        string value = values[0];
        if (value.EndsWith(":80", StringComparison.Ordinal)) value = value[..^3];
        return value.Equals(host, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The TLS record the client sends first, completing <paramref name="early"/> (bytes read past the request head).</summary>
    async Task<byte[]?> ReadClientHelloAsync(byte[] early, CancellationToken ct)
    {
        var buffer = new MemoryStream();
        buffer.Write(early);
        if (!await FillAsync(buffer, TlsClientHello.RecordHeaderLength, ct)) return null;
        if (TlsClientHello.RecordLength(buffer.GetBuffer().AsSpan(0, TlsClientHello.RecordHeaderLength)) is not { } length) return null;
        int total = TlsClientHello.RecordHeaderLength + length;
        if (!await FillAsync(buffer, total, ct)) return null;
        return buffer.ToArray();   // may hold bytes past the record: forwarded upstream as they are
    }

    async Task<bool> FillAsync(MemoryStream buffer, int count, CancellationToken ct)
    {
        byte[] chunk = new byte[4096];
        while (buffer.Length < count)
        {
            int n = await client.ReadAsync(chunk.AsMemory(0, Math.Min(chunk.Length, count - (int)buffer.Length)), ct);
            if (n == 0) return false;
            buffer.Write(chunk, 0, n);
        }
        return true;
    }

    /// <summary>Request line + headers up to the blank line; null when malformed or over <see cref="MaxHeaderBytes"/>.</summary>
    async Task<Head?> ReadHeadAsync(CancellationToken ct)
    {
        byte[] buffer = new byte[MaxHeaderBytes];
        int filled = 0;
        while (true)
        {
            int end = HeadEnd(buffer.AsSpan(0, filled));
            if (end >= 0)
            {
                string text = Encoding.Latin1.GetString(buffer, 0, end);
                var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
                while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
                if (lines.Count == 0 || lines.Any(l => l.Any(ch => ch < 0x20 && ch != '\t' || ch > 0x7E))) return null;
                return new Head(lines[0], lines.Skip(1).ToList(), buffer[end..filled]);
            }
            if (filled == buffer.Length) return null;
            int n = await client.ReadAsync(buffer.AsMemory(filled), ct);
            if (n == 0) return null;
            filled += n;
        }
    }

    /// <summary>Index just past the blank line ending the head, or -1.</summary>
    static int HeadEnd(ReadOnlySpan<byte> data)
    {
        int crlf = data.IndexOf("\r\n\r\n"u8);
        int lf = data.IndexOf("\n\n"u8);
        if (crlf < 0 && lf < 0) return -1;
        if (lf < 0 || (crlf >= 0 && crlf < lf)) return crlf + 4;
        return lf + 2;
    }

    static async Task RelayAsync(Stream a, Stream b, CancellationToken ct)
    {
        using var done = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var ab = Pump(a, b, done.Token);
        var ba = Pump(b, a, done.Token);
        await Task.WhenAny(ab, ba);
        done.Cancel();
        await Task.WhenAll(ab, ba);
    }

    static async Task Pump(Stream from, Stream to, CancellationToken ct)
    {
        try { await from.CopyToAsync(to, ct); }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    static byte[] Status(string status) => Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

    sealed record Head(string RequestLine, IReadOnlyList<string> Headers, byte[] Rest);
}
