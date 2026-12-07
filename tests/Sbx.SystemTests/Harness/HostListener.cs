using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Sbx.SystemTests;

/// <summary>A host-side TCP listener answering every connection with a tiny HTTP 200 — the target of reachability probes.</summary>
public sealed class HostListener : IDisposable
{
    static readonly byte[] Reply = Encoding.ASCII.GetBytes("HTTP/1.0 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok");
    readonly TcpListener listener;
    readonly CancellationTokenSource stop = new();

    public HostListener(IPAddress address)
    {
        listener = new TcpListener(address, 0);
        listener.Start();
        _ = Task.Run(ServeAsync);
    }

    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    async Task ServeAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync(stop.Token);
                var stream = client.GetStream();
                var buffer = new byte[4096];
                using var read = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try { _ = await stream.ReadAsync(buffer, read.Token); } catch (OperationCanceledException) { }   // any request will do
                await stream.WriteAsync(Reply, stop.Token);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
        }
    }

    /// <summary>The host's first non-loopback IPv4 address on an interface that is up, or null.</summary>
    public static IPAddress? LanAddress() =>
        System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));

    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
        stop.Dispose();
    }
}
