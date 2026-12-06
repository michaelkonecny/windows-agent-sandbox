namespace Sbx.Engine;

/// <summary>A parsed proxy request line. Input is untrusted: <see cref="Parse"/> never throws.</summary>
internal abstract record ProxyRequest
{
    /// <summary><c>CONNECT host:port HTTP/1.x</c>; <see cref="Host"/> lowercased, IPv6 brackets removed.</summary>
    public sealed record Connect(string Host, int Port) : ProxyRequest;

    /// <summary>Absolute-form plain HTTP, e.g. <c>GET http://host[:port]/path HTTP/1.1</c>.</summary>
    public sealed record Http(string Method, string Host, int Port, string PathAndQuery, string Version) : ProxyRequest;

    public static ProxyRequest? Parse(string line)
    {
        var parts = line.Split(' ');
        if (parts.Length != 3 || parts[2] is not ("HTTP/1.1" or "HTTP/1.0")) return null;
        string method = parts[0], target = parts[1], version = parts[2];
        if (method.Length == 0 || !method.All(char.IsAsciiLetterUpper)) return null;

        if (method == "CONNECT")
        {
            int colon = target.LastIndexOf(':');
            if (colon <= 0 || !int.TryParse(target.AsSpan(colon + 1), System.Globalization.NumberStyles.None, null, out int port)
                || port is < 1 or > 65535)
                return null;
            string host = target[..colon];
            if (host.StartsWith('[') && host.EndsWith(']')) host = host[1..^1];
            return host.Length == 0 ? null : new Connect(host.ToLowerInvariant(), port);
        }

        if (!target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(target, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttp || uri.Host.Length == 0 || uri.UserInfo.Length > 0)
            return null;
        return new Http(method, uri.IdnHost.Trim('[', ']').ToLowerInvariant(), uri.Port, uri.PathAndQuery, version);
    }
}
