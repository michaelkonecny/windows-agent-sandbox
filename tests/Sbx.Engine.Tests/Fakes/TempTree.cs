namespace Sbx.Engine.Tests;

/// <summary>Deletes a test folder tree without following junctions; clears read-only attributes.</summary>
internal static class TempTree
{
    public static void Delete(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var child in new DirectoryInfo(dir).EnumerateFileSystemInfos())
        {
            if (child.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                if (child is DirectoryInfo) Directory.Delete(child.FullName);
                else File.Delete(child.FullName);
            }
            else if (child is DirectoryInfo) Delete(child.FullName);
            else
            {
                child.Attributes = FileAttributes.Normal;
                child.Delete();
            }
        }
        Directory.Delete(dir);
    }
}
