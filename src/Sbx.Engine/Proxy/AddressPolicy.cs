using System.Net;
using System.Net.Sockets;

namespace Sbx.Engine;

/// <summary>Which upstream addresses the proxy may connect to: public ones only (spec, Network isolation).</summary>
internal static class AddressPolicy
{
    public static bool IsIpLiteral(string host) => IPAddress.TryParse(host, out _);

    /// <summary>False for loopback, private, link-local, unspecified, shared (CGNAT), multicast and reserved addresses, IPv4 or IPv6.</summary>
    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = address.GetAddressBytes();
            return !(b[0] is 0 or 10 or 127 or >= 224
                || b[0] == 100 && (b[1] & 0xC0) == 64          // 100.64.0.0/10
                || b[0] == 169 && b[1] == 254                  // link-local
                || b[0] == 172 && (b[1] & 0xF0) == 16          // 172.16.0.0/12
                || b[0] == 192 && b[1] == 168);
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            byte[] b = address.GetAddressBytes();
            return !(address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6Loopback)
                || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast
                || (b[0] & 0xFE) == 0xFC                       // unique local fc00::/7
                || address.IsIPv4MappedToIPv6);
        }
        return false;
    }
}
