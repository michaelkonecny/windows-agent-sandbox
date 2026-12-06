using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace Sbx.Engine;

/// <summary>One session's HTTP proxy on a free loopback port; lets through only the preset's domains (spec, Network isolation).</summary>
public sealed class SessionProxy : IAsyncDisposable
{
    readonly TcpListener listener;
    readonly IUpstream upstream;
    readonly ILogger log;
    readonly CancellationTokenSource stop = new();
    readonly ConcurrentDictionary<Socket, Task> connections = new();
    Task? acceptLoop;

    SessionProxy(IUpstream upstream, ILogger log)
    {
        this.upstream = upstream;
        this.log = log;
        listener = new TcpListener(IPAddress.Loopback, 0);
    }

    public ushort Port => (ushort)((IPEndPoint)listener.LocalEndpoint).Port;

    /// <summary>Only for <see cref="NetworkPreset.ClaudeApiOnly"/>, the one proxied preset.</summary>
    public static Task<SessionProxy> StartAsync(NetworkPreset preset, ILogger log, CancellationToken ct) =>
        preset == NetworkPreset.ClaudeApiOnly
            ? StartAsync(SocketUpstream.Instance, log, ct)
            : throw new ArgumentException($"no proxy for network preset {preset}", nameof(preset));

    internal static Task<SessionProxy> StartAsync(IUpstream upstream, ILogger log, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var proxy = new SessionProxy(upstream, log);
        proxy.listener.Start();
        proxy.acceptLoop = proxy.AcceptLoopAsync();
        log.LogInformation("proxy listening on 127.0.0.1:{Port}", proxy.Port);
        return Task.FromResult(proxy);
    }

    async Task AcceptLoopAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            Socket socket;
            try { socket = await listener.AcceptSocketAsync(stop.Token); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { break; }
            socket.NoDelay = true;
            connections[socket] = Task.Run(async () =>
            {
                try { await new ProxyConnection(new NetworkStream(socket, ownsSocket: true), upstream, log).RunAsync(stop.Token); }
                catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
                catch (Exception e) { log.LogError(e, "proxy connection failed"); }
                finally
                {
                    socket.Dispose();
                    connections.TryRemove(socket, out _);
                }
            });
        }
    }

    /// <summary>Closes the listener and every open tunnel.</summary>
    public async ValueTask DisposeAsync()
    {
        if (stop.IsCancellationRequested) return;
        stop.Cancel();
        listener.Stop();
        foreach (var socket in connections.Keys) socket.Dispose();
        if (acceptLoop is not null) await acceptLoop;
        await Task.WhenAll(connections.Values);
        stop.Dispose();
        log.LogInformation("proxy stopped");
    }
}
