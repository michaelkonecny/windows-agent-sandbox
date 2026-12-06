using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;

namespace Sbx.Engine;

/// <summary>Junctions and app execution aliases (reparse points).</summary>
internal static unsafe class ReparsePoints
{
    const uint FileReadAttributes = 0x80, GenericWrite = 0x40000000;
    const FILE_SHARE_MODE ShareAll = FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE;
    const FILE_FLAGS_AND_ATTRIBUTES OpenReparse =
        FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS;

    /// <summary>Creates a junction at <paramref name="link"/> (a new, empty folder) pointing at the folder <paramref name="target"/>.</summary>
    public static void CreateJunction(string link, string target)
    {
        target = Path.GetFullPath(target);
        Directory.CreateDirectory(link);
        try
        {
            string substitute = @"\??\" + target;
            byte[] sub = Encoding.Unicode.GetBytes(substitute), print = Encoding.Unicode.GetBytes(target);
            int pathBuffer = sub.Length + 2 + print.Length + 2;
            byte[] buffer = new byte[8 + 8 + pathBuffer];
            BinaryPrimitives.WriteUInt32LittleEndian(buffer, PInvoke.IO_REPARSE_TAG_MOUNT_POINT);
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4), (ushort)(8 + pathBuffer));
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(8), 0);                          // substitute offset
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10), (ushort)sub.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(12), (ushort)(sub.Length + 2)); // print offset
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(14), (ushort)print.Length);
            sub.CopyTo(buffer, 16);
            print.CopyTo(buffer, 16 + sub.Length + 2);

            using var h = Open(link, GenericWrite);
            if (!PInvoke.DeviceIoControl(h, PInvoke.FSCTL_SET_REPARSE_POINT, buffer, default, out _, null))
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"cannot create junction {link} -> {target}");
        }
        catch
        {
            Directory.Delete(link);
            throw;
        }
    }

    /// <summary>The folder a junction points at; null when <paramref name="path"/> isn't a junction.</summary>
    public static string? JunctionTarget(string path)
    {
        byte[]? data = Read(path, PInvoke.IO_REPARSE_TAG_MOUNT_POINT);
        if (data is null) return null;
        int subOffset = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8));
        int subLength = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(10));
        string target = Encoding.Unicode.GetString(data, 16 + subOffset, subLength);
        return target.StartsWith(@"\??\", StringComparison.Ordinal) ? target[4..] : target;
    }

    /// <summary>Removes a junction without touching its target.</summary>
    public static void RemoveJunction(string path)
    {
        if (JunctionTarget(path) is null) throw new IOException($"not a junction: {path}");
        Directory.Delete(path);   // RemoveDirectory on a reparse point removes the link only
    }

    /// <summary>The program a Store app execution alias starts; null when <paramref name="path"/> isn't an alias.</summary>
    public static string? AppExecLinkTarget(string path)
    {
        byte[]? data = Read(path, PInvoke.IO_REPARSE_TAG_APPEXECLINK);
        if (data is null || data.Length < 12) return null;
        // After the 8-byte header: ULONG version, then NUL-terminated UTF-16 strings: package, app id, target, ...
        var strings = Encoding.Unicode.GetString(data, 12, data.Length - 12).Split('\0');
        return strings.Length > 2 && strings[2].Length > 0 ? strings[2] : null;
    }

    static byte[]? Read(string path, uint tag)
    {
        try
        {
            if (!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }

        using var h = Open(path, FileReadAttributes);
        byte[] buffer = new byte[PInvoke.MAXIMUM_REPARSE_DATA_BUFFER_SIZE];
        if (!PInvoke.DeviceIoControl(h, PInvoke.FSCTL_GET_REPARSE_POINT, default, buffer, out uint returned, null))
            return null;
        if (returned < 8 || BinaryPrimitives.ReadUInt32LittleEndian(buffer) != tag) return null;
        return buffer[..(int)returned];
    }

    static SafeFileHandle Open(string path, uint access)
    {
        var h = PInvoke.CreateFile(path, access, ShareAll, null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, OpenReparse, null);
        if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), $"cannot open {path}");
        return h;
    }
}
