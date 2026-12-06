using System.ComponentModel;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;

namespace Sbx.Engine;

/// <summary>Hardlinks and file identity.</summary>
internal static class FileLinks
{
    public static void CreateHardLink(string link, string existing)
    {
        if (!PInvoke.CreateHardLink(link, existing))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"cannot hardlink {link} -> {existing}");
    }

    /// <summary>Volume serial number and file index: equal for two paths of one file (hardlinks).</summary>
    public static (uint Volume, ulong Index) Identity(string path)
    {
        using var h = PInvoke.CreateFile(path, 0,
            FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE,
            null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS, null);
        if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), $"cannot open {path}");
        if (!PInvoke.GetFileInformationByHandle(h, out var info))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"cannot read file information of {path}");
        return (info.dwVolumeSerialNumber, (ulong)info.nFileIndexHigh << 32 | info.nFileIndexLow);
    }

    /// <summary>Number of hardlinks to the file.</summary>
    public static uint LinkCount(string path)
    {
        using var h = PInvoke.CreateFile(path, 0,
            FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE,
            null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS, null);
        if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), $"cannot open {path}");
        if (!PInvoke.GetFileInformationByHandle(h, out var info))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"cannot read file information of {path}");
        return info.nNumberOfLinks;
    }
}
