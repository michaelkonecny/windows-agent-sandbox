using System.Net;

namespace Sbx.Engine;

/// <summary>Name resolution and outbound connections for the proxy; faked in tests.</summary>
internal interface IUpstream
{
    Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct);
    Task<Stream> ConnectAsync(IPEndPoint endpoint, CancellationToken ct);
}
