namespace Sbx.Engine;

/// <summary>What shell lookup needs from the host; faked in tests.</summary>
internal interface IShellHost
{
    bool FileExists(string path);
    /// <summary>Subfolders of <paramref name="path"/>; empty when it doesn't exist.</summary>
    IEnumerable<string> Subfolders(string path);
    /// <summary>The program an app execution alias (Store app) points at; null when <paramref name="path"/> isn't one.</summary>
    string? AppExecLinkTarget(string path);
    string? Variable(string name);
}
