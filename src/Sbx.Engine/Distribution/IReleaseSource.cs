namespace Sbx.Engine;

/// <summary>Where sbx's releases come from and how one is installed: Velopack over GitHub Releases or a local folder; faked in tests.</summary>
public interface IReleaseSource
{
    /// <summary>Installed by sbx-win-Setup.exe (Velopack finds its install); false for dev builds and the test zip.</summary>
    bool IsInstalled { get; }
    /// <summary>The installed version; null when not installed.</summary>
    string? CurrentVersion { get; }
    /// <summary>The newest stable release when newer than <see cref="CurrentVersion"/>, else null.</summary>
    string? Latest(TimeSpan timeout);
    /// <summary>Downloads the newest release (delta when possible), reporting percent; returns its version.</summary>
    string Download(Action<int> progress);
    /// <summary>Hands over to Velopack's updater: it waits for this process to exit, then swaps <c>current\</c>. Silent, no restart.</summary>
    void ApplyAfterExit();
}
