namespace Sbx.Engine.Tests.Proxy;

/// <summary>Builds a minimal TLS 1.2-style ClientHello record, optionally with an SNI extension.</summary>
internal static class ClientHello
{
    public static byte[] Build(string? hostname, bool extraExtensionFirst = false)
    {
        var extensions = new List<byte>();
        if (extraExtensionFirst)
            extensions.AddRange([0x00, 0x0b, 0x00, 0x02, 0x01, 0x00]);   // ec_point_formats
        if (hostname is not null)
        {
            byte[] name = System.Text.Encoding.ASCII.GetBytes(hostname);
            var entry = new List<byte> { 0x00 };
            entry.AddRange(U16(name.Length));
            entry.AddRange(name);
            var list = new List<byte>(U16(entry.Count));
            list.AddRange(entry);
            extensions.AddRange([0x00, 0x00]);
            extensions.AddRange(U16(list.Count));
            extensions.AddRange(list);
        }

        var body = new List<byte> { 0x03, 0x03 };
        body.AddRange(new byte[32]);                 // random
        body.Add(0x00);                              // session id length
        body.AddRange([0x00, 0x02, 0x00, 0xff]);     // cipher suites
        body.AddRange([0x01, 0x00]);                 // compression methods
        body.AddRange(U16(extensions.Count));
        body.AddRange(extensions);

        var handshake = new List<byte> { 0x01, (byte)(body.Count >> 16), (byte)(body.Count >> 8), (byte)body.Count };
        handshake.AddRange(body);
        var record = new List<byte> { 0x16, 0x03, 0x01 };
        record.AddRange(U16(handshake.Count));
        record.AddRange(handshake);
        return [.. record];
    }

    static byte[] U16(int n) => [(byte)(n >> 8), (byte)n];
}
