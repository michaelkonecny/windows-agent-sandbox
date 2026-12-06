using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Sbx.Engine;

namespace Sbx.Engine.Tests.Proxy;

/// <summary>DNS from a table; connections go to a loopback server that runs <see cref="Behaviour"/>. Records every lookup and connect.</summary>
internal sealed class FakeUpstream : IUpstream, IDisposable
{
    readonly TcpListener server = new(IPAddress.Loopback, 0);

    public FakeUpstream() => server.Start();

    public Dictionary<string, IPAddress[]> Dns { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["api.anthropic.com"] = [IPAddress.Parse("160.79.104.10")],
        ["platform.claude.com"] = [IPAddress.Parse("104.18.1.1")],
        ["c.pki.goog"] = [IPAddress.Parse("142.250.1.1")],
        ["example.com"] = [IPAddress.Parse("93.184.215.14")],
    };

    public ConcurrentQueue<string> Resolved { get; } = new();
    public ConcurrentQueue<IPEndPoint> Connected { get; } = new();
    /// <summary>Everything upstream received, per connection, once it closed.</summary>
    public ConcurrentQueue<byte[]> Received { get; } = new();

    /// <summary>Server side of each upstream connection. Default: echo.</summary>
    public Func<Stream, Task> Behaviour { get; set; } = async s =>
    {
        byte[] buf = new byte[4096];
        int n;
        while ((n = await s.ReadAsync(buf)) > 0) await s.WriteAsync(buf.AsMemory(0, n));
    };

    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
    {
        Resolved.Enqueue(host);
        return Task.FromResult(Dns.TryGetValue(host, out var a) ? a : throw new SocketException((int)SocketError.HostNotFound));
    }

    public async Task<Stream> ConnectAsync(IPEndPoint endpoint, CancellationToken ct)
    {
        Connected.Enqueue(endpoint);
        var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)server.LocalEndpoint, ct);
        var accepted = await server.AcceptTcpClientAsync(ct);
        _ = Task.Run(async () =>
        {
            using var _ = accepted;
            var recording = new RecordingStream(accepted.GetStream());
            try { await Behaviour(recording); } catch (IOException) { }
            Received.Enqueue(recording.Captured.ToArray());
        }, ct);
        return client.GetStream();
    }

    public void Dispose() => server.Stop();

    sealed class RecordingStream(Stream inner) : Stream
    {
        public MemoryStream Captured { get; } = new();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = inner.Read(buffer, offset, count);
            Captured.Write(buffer, offset, n);
            return n;
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            int n = await inner.ReadAsync(buffer, ct);
            Captured.Write(buffer.Span[..n]);
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => inner.WriteAsync(buffer, ct);
    }
}
