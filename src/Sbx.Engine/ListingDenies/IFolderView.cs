namespace Sbx.Engine;

/// <summary>The filesystem as ListingDenies sees it; faked in tests.</summary>
internal interface IFolderView
{
    /// <summary>Full paths of the folders directly inside <paramref name="path"/>; empty when unreadable.</summary>
    IEnumerable<string> Subfolders(string path);
    /// <summary>True for a junction or any other reparse point.</summary>
    bool IsJunction(string path);
}
