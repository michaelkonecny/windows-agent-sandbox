using System.Buffers.Binary;

namespace Sbx.Engine;

/// <summary>Reads the SNI (server name indication) from a TLS ClientHello record. Input is untrusted: never throws.</summary>
internal static class TlsClientHello
{
    public const int RecordHeaderLength = 5;
    /// <summary>TLS record payload limit (2^14) plus room for compression/padding allowances.</summary>
    public const int MaxRecordLength = 16384 + 2048;

    /// <summary>Length of the record starting with <paramref name="header"/> (5 bytes), or null when it isn't a handshake record.</summary>
    public static int? RecordLength(ReadOnlySpan<byte> header)
    {
        if (header.Length < RecordHeaderLength || header[0] != 0x16 || header[1] != 0x03) return null;
        int length = BinaryPrimitives.ReadUInt16BigEndian(header[3..5]);
        return length is 0 or > MaxRecordLength ? null : length;
    }

    /// <summary>The host name in the SNI extension, lowercased; null for anything else (no SNI, truncated, garbage).</summary>
    public static string? TryGetSni(ReadOnlySpan<byte> data)
    {
        if (RecordLength(data) is not { } recordLength || data.Length < RecordHeaderLength + recordLength) return null;
        var r = new Reader(data.Slice(RecordHeaderLength, recordLength));
        if (!r.U8(out byte type) || type != 0x01) return null;                        // ClientHello
        if (!r.U24(out int helloLength) || !r.Sub(helloLength, out var hello)) return null;
        if (!hello.Skip(2 + 32)) return null;                                          // version, random
        if (!hello.U8(out byte sessionLength) || !hello.Skip(sessionLength)) return null;
        if (!hello.U16(out int ciphersLength) || !hello.Skip(ciphersLength)) return null;
        if (!hello.U8(out byte compressionLength) || !hello.Skip(compressionLength)) return null;
        if (!hello.U16(out int extensionsLength) || !hello.Sub(extensionsLength, out var extensions)) return null;
        while (extensions.Remaining >= 4)
        {
            if (!extensions.U16(out int extType) || !extensions.U16(out int extLength) || !extensions.Sub(extLength, out var ext))
                return null;
            if (extType != 0x0000) continue;
            if (!ext.U16(out int listLength) || !ext.Sub(listLength, out var list)) return null;
            while (list.Remaining >= 3)
            {
                if (!list.U8(out byte nameType) || !list.U16(out int nameLength) || !list.Bytes(nameLength, out var name)) return null;
                if (nameType == 0x00) return HostName(name);
            }
            return null;
        }
        return null;
    }

    static string? HostName(ReadOnlySpan<byte> name)
    {
        if (name.Length is 0 or > 253) return null;
        foreach (byte b in name)
            if (!(b is (byte)'.' or (byte)'-' || char.IsAsciiLetterOrDigit((char)b))) return null;
        return System.Text.Encoding.ASCII.GetString(name).ToLowerInvariant();
    }

    ref struct Reader(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> rest = data;

        public readonly int Remaining => rest.Length;

        public bool Skip(int n) { if (n > rest.Length) return false; rest = rest[n..]; return true; }

        public bool U8(out byte v) { v = 0; if (rest.Length < 1) return false; v = rest[0]; rest = rest[1..]; return true; }

        public bool U16(out int v)
        {
            v = 0;
            if (rest.Length < 2) return false;
            v = BinaryPrimitives.ReadUInt16BigEndian(rest);
            rest = rest[2..];
            return true;
        }

        public bool U24(out int v)
        {
            v = 0;
            if (rest.Length < 3) return false;
            v = rest[0] << 16 | rest[1] << 8 | rest[2];
            rest = rest[3..];
            return true;
        }

        public bool Bytes(int n, out ReadOnlySpan<byte> v)
        {
            v = default;
            if (n > rest.Length) return false;
            v = rest[..n];
            rest = rest[n..];
            return true;
        }

        public bool Sub(int n, out Reader sub)
        {
            sub = default;
            if (!Bytes(n, out var bytes)) return false;
            sub = new Reader(bytes);
            return true;
        }
    }
}
